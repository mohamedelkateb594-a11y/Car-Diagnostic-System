using Contracts;

namespace VehicleData;

// PROVISIONAL: these types mirror API_CONTRACTS.md section 6.1 (PR "contract: vehicle definition
// metadata"), which is not approved yet. When it is approved they move to src/Contracts and this
// file is deleted; only the namespace of the consumers changes.

public enum VerificationLevel { SampleUnverified, Standard, CrossChecked, Official, Verified }

public enum MatchBasis { Vin, MakeModelYearEngine, MakeModelYear, MakeModel }

public sealed record DataSourceInfo(
    string SourceId,
    string Name,
    string? Url,
    string License,
    string? Attribution,
    DateOnly? RetrievedOn,
    string? Version,
    VerificationLevel Verification,
    string? Notes);

public sealed record VehicleMatch(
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

public sealed record EcuDefinition(
    string EcuDefinitionId,
    string DisplayName,
    string? System,
    string? RequestCanId,
    string? ResponseCanId,
    IReadOnlyList<string> SupportedServices,
    SupportLevel Applicability,
    string SourceId);

public sealed record ParameterDefinition(
    string ParameterId,
    string Name,
    string? Unit,
    string? Description,
    string? DecodeFormula,
    SupportLevel Applicability,
    string SourceId);
