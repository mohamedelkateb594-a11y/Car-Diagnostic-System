using Contracts;

namespace VehicleData;

// These are VehicleData's OWN data-layer types for reading the definition database. They are NOT shared
// contracts and no other project depends on them. Shared types come only from src/Contracts
// (OperationResult, VehicleIdentity, DtcRecord, SupportLevel ...); see VehicleIdentityMapper and
// SqliteVehicleDefinitionRepository.FindDtcAsync for the mapping to them.

public enum VerificationLevel { SampleUnverified, Standard, CrossChecked, Official, Verified }

public enum MatchBasis { MakeModelYearEngine, MakeModelYear, MakeModel }

public sealed record DataSourceRecord(
    string SourceId,
    string Name,
    string? Url,
    string License,
    string? LicenseUrl,
    DateOnly? RetrievedOn,
    VerificationLevel Verification,
    string? Notes);

public sealed record VehicleVariantInfo(
    string DefinitionId,
    string Make,
    string Model,
    int? YearFrom,
    int? YearTo,
    string? Engine,
    string? Market,
    double Confidence,
    MatchBasis Basis,
    string SourceId,
    VerificationLevel Verification);

public sealed record EcuInfo(
    string EcuDefinitionId,
    string DisplayName,
    string? System,
    string? RequestCanId,
    string? ResponseCanId,
    IReadOnlyList<string> SupportedServices,
    SupportLevel Applicability,
    string SourceId);

/// <param name="MinValue">PID only: lower end of the range the standard defines for the decoded value, when recorded.</param>
/// <param name="MaxValue">PID only: upper end of that range.</param>
/// <param name="ByteLength">PID only: number of data bytes of the response.</param>
public sealed record ParameterInfo(
    string ParameterId,
    string Name,
    string? Unit,
    string? Description,
    string? DecodeFormula,
    SupportLevel Applicability,
    string SourceId,
    double? MinValue = null,
    double? MaxValue = null,
    int? ByteLength = null);
