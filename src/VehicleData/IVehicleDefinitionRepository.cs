namespace VehicleData;

// PROVISIONAL: same shape as API_CONTRACTS.md section 6; moves to src/Contracts once approved.
public interface IVehicleDefinitionRepository
{
    Task<IReadOnlyList<VehicleMatch>> FindByVinAsync(string vin, CancellationToken ct);

    Task<IReadOnlyList<VehicleMatch>> SearchAsync(
        string? make, string? model, int? year, string? engine, CancellationToken ct);

    Task<IReadOnlyList<EcuDefinition>> GetEcusAsync(string vehicleDefinitionId, CancellationToken ct);

    Task<IReadOnlyList<ParameterDefinition>> GetParametersAsync(string ecuDefinitionId, CancellationToken ct);

    Task<DataSourceInfo?> GetSourceAsync(string sourceId, CancellationToken ct);
}
