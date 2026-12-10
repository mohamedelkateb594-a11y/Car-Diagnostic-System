using Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using VehicleData;
using VdEcu = VehicleData.EcuInfo;

namespace Diagnostic.Presentation.Vehicles;

public enum CatalogState
{
    /// <summary>Start-up has not run yet.</summary>
    NotLoaded,

    /// <summary>The definition file is being seeded/loaded.</summary>
    Loading,

    /// <summary>Definitions are loaded and can be read.</summary>
    Loaded,

    /// <summary>Loading failed. <see cref="CatalogStatus.ErrorCode"/> says why. No definition data is available.</summary>
    Unavailable,
}

/// <summary>What the UI may say about the vehicle definition data. Nothing here comes from a connected car.</summary>
public sealed record CatalogStatus(
    CatalogState State,
    string? ErrorCode = null,
    string? Message = null,
    bool ContainsSampleData = false,
    int? DataVersion = null,
    string? FilePath = null);

/// <summary>
/// The application's view of <see cref="VehicleDataService"/>: runs the start-up load (LoadOrSeed) and exposes
/// read-only queries to the screens. It never writes definition data and never talks to an ECU.
/// A definition says what is known about a vehicle model; it does not say what a connected car supports.
/// </summary>
public sealed class VehicleCatalog
{
    private readonly VehicleDataService _service;
    private readonly string _seedFilePath;
    private readonly ILogger _logger;
    private CatalogStatus _status = new(CatalogState.NotLoaded);

    /// <param name="service">Service over the per-user (writable) definition file.</param>
    /// <param name="seedFilePath">The definition file shipped next to the application, copied only on first run.</param>
    public VehicleCatalog(VehicleDataService service, string seedFilePath, ILogger<VehicleCatalog>? logger = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        ArgumentException.ThrowIfNullOrWhiteSpace(seedFilePath);
        _seedFilePath = seedFilePath;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>Raised after every status change, on the context that called <see cref="InitializeAsync"/>.</summary>
    public event EventHandler? StatusChanged;

    public CatalogStatus Status => Volatile.Read(ref _status);

    /// <summary>The per-user definition file the application reads (and where signed updates are installed).</summary>
    public string DefinitionFilePath => _service.DefinitionFilePath;

    public string SeedFilePath => _seedFilePath;

    /// <summary>
    /// Start-up step: LoadOrSeed. Copies the shipped seed to the per-user file only when that file does not exist
    /// (an existing user file is never overwritten, even when damaged), then loads it. Safe to call again to retry.
    /// Never throws for bad data: the outcome is in the returned status.
    /// </summary>
    public async Task<CatalogStatus> InitializeAsync()
    {
        SetStatus(new CatalogStatus(CatalogState.Loading, FilePath: _service.DefinitionFilePath));

        CatalogStatus result;
        try
        {
            // File I/O off the calling (UI) thread; the continuation returns to the caller's context.
            var load = await Task.Run(() => _service.LoadOrSeed(_seedFilePath));
            result = ToStatus(load);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Vehicle definition start-up failed unexpectedly.");
            result = new CatalogStatus(
                CatalogState.Unavailable, "DB_UNEXPECTED_ERROR", ex.Message, FilePath: _service.DefinitionFilePath);
        }

        if (result.State == CatalogState.Loaded)
        {
            _logger.LogInformation(
                "Vehicle definitions loaded from {Path} (data version {Version}, sample data: {Sample}).",
                result.FilePath, result.DataVersion, result.ContainsSampleData);
        }
        else
        {
            _logger.LogWarning(
                "Vehicle definitions unavailable ({Code}): {Message}", result.ErrorCode, result.Message);
        }

        SetStatus(result);
        return result;
    }

    /// <summary>Every variant in the loaded definitions, ordered by make, model and first year. Empty when not loaded.</summary>
    public async Task<IReadOnlyList<VehicleVariantInfo>> GetVariantsAsync(CancellationToken ct)
    {
        var reader = _service.Reader;
        if (reader is null)
        {
            return Array.Empty<VehicleVariantInfo>();
        }

        return await reader.SearchAsync(null, null, null, null, ct);
    }

    /// <summary>ECU definitions for one variant (generic OBD-II first). Empty when not loaded or the id is unknown.</summary>
    public async Task<IReadOnlyList<VdEcu>> GetEcusAsync(string variantDefinitionId, CancellationToken ct)
    {
        var reader = _service.Reader;
        if (reader is null || string.IsNullOrWhiteSpace(variantDefinitionId))
        {
            return Array.Empty<VdEcu>();
        }

        return await reader.GetEcusAsync(variantDefinitionId, ct);
    }

    private CatalogStatus ToStatus(OperationResult<DefinitionDatabaseInfo> load)
    {
        if (load.Status == OperationStatus.Success)
        {
            var set = _service.Definitions;
            return new CatalogStatus(
                CatalogState.Loaded,
                ContainsSampleData: set?.ContainsSampleData ?? false,
                DataVersion: set?.DataVersion,
                FilePath: _service.DefinitionFilePath);
        }

        return new CatalogStatus(
            CatalogState.Unavailable, load.ErrorCode, load.Message, FilePath: _service.DefinitionFilePath);
    }

    private void SetStatus(CatalogStatus status)
    {
        Volatile.Write(ref _status, status);
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }
}
