using System.Text.Json.Serialization;

namespace VehicleData;

// JSON shape of the runtime definition file. It is the SAME payload format that tools/data-import validates
// (data/vehicle-definitions/sources/seed_data.json) plus an optional "meta" block and two optional per-ECU lists
// ("dids", "supported_services"). Unknown properties are ignored. Plain System.Text.Json: no new dependency.

internal sealed class DefinitionFileDto
{
    [JsonPropertyName("meta")] public MetaDto? Meta { get; set; }
    [JsonPropertyName("sources")] public List<SourceDto?>? Sources { get; set; }
    [JsonPropertyName("manufacturers")] public List<ManufacturerDto?>? Manufacturers { get; set; }
    [JsonPropertyName("generic_ecus")] public List<EcuDto?>? GenericEcus { get; set; }
    [JsonPropertyName("dtcs")] public List<DtcDto?>? Dtcs { get; set; }
    [JsonPropertyName("pids")] public List<PidDto?>? Pids { get; set; }
    [JsonPropertyName("dids")] public List<DidDto?>? Dids { get; set; }
    [JsonPropertyName("services")] public List<ServiceDto?>? Services { get; set; }
}

internal sealed class MetaDto
{
    [JsonPropertyName("format_version")] public int? FormatVersion { get; set; }
    [JsonPropertyName("data_version")] public int? DataVersion { get; set; }
    [JsonPropertyName("generated_at")] public string? GeneratedAt { get; set; }
}

internal sealed class SourceDto
{
    [JsonPropertyName("key")] public string? Key { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("url")] public string? Url { get; set; }
    [JsonPropertyName("license")] public string? License { get; set; }
    [JsonPropertyName("license_url")] public string? LicenseUrl { get; set; }
    [JsonPropertyName("retrieved_at")] public string? RetrievedAt { get; set; }
    [JsonPropertyName("verification")] public string? Verification { get; set; }
    [JsonPropertyName("notes")] public string? Notes { get; set; }
}

internal sealed class ManufacturerDto
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("country")] public string? Country { get; set; }
    [JsonPropertyName("source")] public string? Source { get; set; }
    [JsonPropertyName("models")] public List<ModelDto?>? Models { get; set; }
}

internal sealed class ModelDto
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("generation")] public string? Generation { get; set; }
    [JsonPropertyName("source")] public string? Source { get; set; }
    [JsonPropertyName("variants")] public List<VariantDto?>? Variants { get; set; }
}

internal sealed class VariantDto
{
    [JsonPropertyName("year_from")] public int? YearFrom { get; set; }
    [JsonPropertyName("year_to")] public int? YearTo { get; set; }
    [JsonPropertyName("engine_code")] public string? EngineCode { get; set; }
    [JsonPropertyName("market")] public string? Market { get; set; }
    [JsonPropertyName("source")] public string? Source { get; set; }
    [JsonPropertyName("ecus")] public List<EcuDto?>? Ecus { get; set; }
}

internal sealed class EcuDto
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("protocol")] public string? Protocol { get; set; }
    [JsonPropertyName("tx_id")] public string? TxId { get; set; }
    [JsonPropertyName("rx_id")] public string? RxId { get; set; }
    [JsonPropertyName("source")] public string? Source { get; set; }
    [JsonPropertyName("dids")] public List<DidDto?>? Dids { get; set; }
    [JsonPropertyName("supported_services")] public List<ServiceDto?>? SupportedServices { get; set; }
}

internal sealed class DtcDto
{
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("source")] public string? Source { get; set; }
    [JsonPropertyName("is_generic")] public bool? IsGeneric { get; set; }
}

internal sealed class PidDto
{
    [JsonPropertyName("service")] public int? Service { get; set; }
    [JsonPropertyName("pid")] public int? Pid { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("num_bytes")] public int? NumBytes { get; set; }
    [JsonPropertyName("formula")] public string? Formula { get; set; }
    [JsonPropertyName("unit")] public string? Unit { get; set; }
    [JsonPropertyName("min_value")] public double? MinValue { get; set; }
    [JsonPropertyName("max_value")] public double? MaxValue { get; set; }
    [JsonPropertyName("source")] public string? Source { get; set; }
}

internal sealed class DidDto
{
    [JsonPropertyName("did")] public int? Did { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("data_type")] public string? DataType { get; set; }
    [JsonPropertyName("length")] public int? Length { get; set; }
    [JsonPropertyName("source")] public string? Source { get; set; }
}

internal sealed class ServiceDto
{
    [JsonPropertyName("protocol_family")] public string? ProtocolFamily { get; set; }
    [JsonPropertyName("service_id")] public int? ServiceId { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("risk_level")] public string? RiskLevel { get; set; }
    [JsonPropertyName("source")] public string? Source { get; set; }
}
