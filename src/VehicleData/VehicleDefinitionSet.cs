namespace VehicleData;

// Immutable, validated in-memory model of a definition file. Built only by VehicleDefinitionLoader.

internal sealed record VariantRow(
    long Id, string Make, string Model, int YearFrom, int? YearTo, string? Engine, string? Market, string SourceKey);

internal sealed record ServiceRow(string ProtocolFamily, int ServiceId);

internal sealed record DidRow(int Did, string Name, string SourceKey);

internal sealed record EcuRow(
    long Id, long? VariantId, string Name, string Protocol, string? TxId, string? RxId, string SourceKey,
    IReadOnlyList<ServiceRow> Services, IReadOnlyList<DidRow> Dids);

// NumBytes, MinValue and MaxValue come from the data (num_bytes, min_value, max_value); the defaults only serve code
// that builds a row by hand.
internal sealed record PidRow(
    int Service, int Pid, string Name, string? Unit, string Formula, string SourceKey,
    int NumBytes = 1, double? MinValue = null, double? MaxValue = null);

internal sealed record DtcRow(string Code, string Description, string SourceKey, bool IsGeneric);

public sealed class VehicleDefinitionSet
{
    internal VehicleDefinitionSet(
        int formatVersion, int dataVersion, DateTimeOffset? generatedAtUtc, string contentSha256,
        IReadOnlyDictionary<string, DataSourceRecord> sources, IReadOnlyList<VariantRow> variants,
        IReadOnlyList<EcuRow> ecus, IReadOnlyList<PidRow> pids, IReadOnlyList<DtcRow> dtcs,
        IReadOnlyDictionary<string, int> rowCounts)
    {
        FormatVersion = formatVersion;
        DataVersion = dataVersion;
        GeneratedAtUtc = generatedAtUtc;
        ContentSha256 = contentSha256;
        Sources = sources;
        Variants = variants;
        Ecus = ecus;
        Pids = pids;
        Dtcs = dtcs;
        RowCounts = rowCounts;
        ContainsSampleData = sources.Values.Any(s => s.Verification == VerificationLevel.SampleUnverified);
    }

    /// <summary>Version of the JSON format (meta.format_version, default 1).</summary>
    public int FormatVersion { get; }

    /// <summary>meta.data_version, or 0 when the file is unversioned (e.g. the bundled seed file).</summary>
    public int DataVersion { get; }

    public DateTimeOffset? GeneratedAtUtc { get; }

    /// <summary>Lower-case hex SHA-256 of the exact file bytes. Integrity check only; NOT a signature.</summary>
    public string ContentSha256 { get; }

    public bool ContainsSampleData { get; }

    /// <summary>Same keys as the former database table counts.</summary>
    public IReadOnlyDictionary<string, int> RowCounts { get; }

    internal IReadOnlyDictionary<string, DataSourceRecord> Sources { get; }
    internal IReadOnlyList<VariantRow> Variants { get; }
    internal IReadOnlyList<EcuRow> Ecus { get; }
    internal IReadOnlyList<PidRow> Pids { get; }
    internal IReadOnlyList<DtcRow> Dtcs { get; }
}

/// <summary>Thrown when a definition file cannot be used. Nothing is partially loaded.</summary>
public sealed class VehicleDefinitionFormatException : IOException
{
    public VehicleDefinitionFormatException(
        string code, string message, IReadOnlyList<string>? errors = null, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        Errors = errors ?? Array.Empty<string>();
    }

    /// <summary>DEFS_NOT_FOUND, DEFS_TOO_LARGE, DEFS_NOT_JSON, DEFS_FORMAT_UNSUPPORTED or DEFS_INVALID.</summary>
    public string Code { get; }

    public IReadOnlyList<string> Errors { get; }
}
