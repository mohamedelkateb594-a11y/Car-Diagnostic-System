using Contracts;

namespace VehicleData;

/// <summary>
/// Read-only access to vehicle definitions. Same operations (and signatures) as the former SQLite repository, so
/// callers do not depend on the storage format. Local to VehicleData: it is not a shared contract.
/// </summary>
public interface IVehicleDefinitionReader
{
    Task<IReadOnlyList<VehicleVariantInfo>> FindByVinAsync(string vin, CancellationToken ct);

    Task<IReadOnlyList<VehicleVariantInfo>> SearchAsync(
        string? make, string? model, int? year, string? engine, CancellationToken ct);

    Task<IReadOnlyList<EcuInfo>> GetEcusAsync(string vehicleDefinitionId, CancellationToken ct);

    Task<IReadOnlyList<ParameterInfo>> GetParametersAsync(string ecuDefinitionId, CancellationToken ct);

    Task<DataSourceRecord?> GetSourceAsync(string sourceId, CancellationToken ct);

    Task<DtcRecord?> FindDtcAsync(string code, string? make, CancellationToken ct);
}
