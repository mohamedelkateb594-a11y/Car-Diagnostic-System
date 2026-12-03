namespace Contracts;

/// <summary>An identification field of an ECU.</summary>
public enum EcuInfoField
{
    PartNumber,
    SoftwareVersion,
    HardwareNumber,
    Supplier,
    CalibrationId,
    EcuName
}

/// <summary>The outcome of reading one field. Nothing is filled in when the ECU sends no value.</summary>
/// <param name="Status">
/// Success: the text is in <paramref name="Value"/>. PartialSuccess: data arrived but is not readable text,
/// so only <paramref name="RawValue"/> holds it. Any other status: there is no value.
/// </param>
/// <param name="Value">Text sent by the ECU; not null only when the status is Success.</param>
/// <param name="RawValue">Data bytes of the ECU reply in hex; null when no data arrived.</param>
/// <param name="Identifier">What was requested, for example uds.did.F187 or obd2.09.04.</param>
/// <param name="Message">Why there is no value; null on success.</param>
public sealed record EcuInfoEntry(
    EcuInfoField Field,
    OperationStatus Status,
    string? Value,
    string? RawValue,
    string Identifier,
    string? Message);

/// <summary>
/// Identification of one ECU. Every field has at least one entry; a field for which the ECU sends several
/// values (calibration IDs) has one entry per value.
/// </summary>
public sealed record EcuInfo(
    string EcuId,
    IReadOnlyList<EcuInfoEntry> Entries);
