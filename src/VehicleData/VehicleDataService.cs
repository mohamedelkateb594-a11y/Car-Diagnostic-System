using Contracts;

namespace VehicleData;

/// <summary>
/// Single entry point for the application (Windows UI, diagnostic engine) to the vehicle definition data:
/// load/reload the definition file, expose the read-only <see cref="IVehicleDefinitionReader"/>, and apply signed
/// update packages. Owned by Developer B; the consumers (Developer A/C) only call this class.
///
/// Behaviour:
/// - <see cref="Load"/> never throws for bad data; it returns an <see cref="OperationResult{T}"/> with codes
///   DB_NOT_FOUND, DB_SCHEMA_UNSUPPORTED, DB_UNREADABLE. A failed (re)load keeps the previously loaded data.
/// - <see cref="ApplyPackage"/> accepts ONLY signed packages (see PACKAGE_SIGNING_IMPLEMENTATION.md). If the new file
///   cannot be loaded after install, the previous file is restored automatically.
/// - Data is read-only after loading; a new file takes effect after a successful load, no rebuild needed.
///
/// Not real-vehicle evidence: this class only reads definitions. It says nothing about what a connected car supports.
/// </summary>
public sealed class VehicleDataService
{
    private readonly object _lock = new();
    private JsonVehicleDefinitionRepository? _repository;

    /// <param name="definitionFilePath">The definition file the application loads. Must be in a writable location
    /// if updates are to be applied (see <see cref="DefaultDataDirectory"/>).</param>
    public VehicleDataService(string definitionFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionFilePath);
        DefinitionFilePath = Path.GetFullPath(definitionFilePath);
    }

    public string DefinitionFilePath { get; }

    /// <summary>Per-user writable folder for the definition file, anti-rollback state and audit log.</summary>
    public static string DefaultDataDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CarDiagnosticSystem", "VehicleData");

    /// <summary>Service over the per-user file; seeds nothing: call <see cref="Load"/> and handle DB_NOT_FOUND.</summary>
    public static VehicleDataService CreateDefault() =>
        new(Path.Combine(DefaultDataDirectory(), DefinitionDataLocator.DefaultFileName));

    /// <summary>The loaded reader, or null until a load succeeded.</summary>
    public IVehicleDefinitionReader? Reader
    {
        get { lock (_lock) return _repository; }
    }

    /// <summary>The loaded definition set (sources, counts, sample flag), or null until a load succeeded.</summary>
    public VehicleDefinitionSet? Definitions
    {
        get { lock (_lock) return _repository?.Definitions; }
    }

    /// <summary>(Re)loads and validates the file. On failure the previous data (if any) stays active.</summary>
    public OperationResult<DefinitionDatabaseInfo> Load()
    {
        try
        {
            var set = VehicleDefinitionLoader.LoadFile(DefinitionFilePath);
            var repository = new JsonVehicleDefinitionRepository(set);
            lock (_lock) _repository = repository;
            return JsonDefinitionInfoReader.FromSet(DefinitionFilePath, set);
        }
        catch (VehicleDefinitionFormatException ex)
        {
            return ex.Code switch
            {
                "DEFS_NOT_FOUND" => Fail(OperationStatus.Failed, "DB_NOT_FOUND", "Vehicle definition file was not found."),
                "DEFS_FORMAT_UNSUPPORTED" => Fail(OperationStatus.Unsupported, "DB_SCHEMA_UNSUPPORTED", ex.Message),
                _ => Fail(OperationStatus.InvalidResponse, "DB_UNREADABLE", ex.Message),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(OperationStatus.Failed, "DB_UNREADABLE", "Definition file could not be read: " + ex.Message);
        }
    }

    /// <summary>
    /// Verifies and installs a signed package folder, then reloads. The anti-rollback state and audit log are kept
    /// beside the definition file. Returns the installer result unchanged, except that a package which installed but
    /// cannot be loaded is rolled back (Code UPDATE_LOAD_FAILED_ROLLED_BACK, outcome Rejected).
    /// </summary>
    public DefinitionUpdateResult ApplyPackage(string packageDirectory, DefinitionPackageVerifier verifier, DateTimeOffset? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        ArgumentNullException.ThrowIfNull(verifier);

        var dir = Path.GetDirectoryName(DefinitionFilePath) ?? Directory.GetCurrentDirectory();
        var result = SignedPackageInstaller.Install(
            packageDirectory,
            DefinitionFilePath,
            Path.Combine(dir, "package-state.json"),
            Path.Combine(dir, "audit.log"),
            verifier,
            now);

        if (result.Outcome != DefinitionUpdateOutcome.Installed)
            return result;

        var loaded = Load();
        if (loaded.Status == OperationStatus.Success)
            return result;

        // The verified file was installed but this build cannot use it: put the previous file back.
        var rollback = DefinitionDataUpdater.Rollback(DefinitionFilePath);
        Load();
        return new DefinitionUpdateResult(
            DefinitionUpdateOutcome.Rejected,
            "UPDATE_LOAD_FAILED_ROLLED_BACK",
            "The installed file could not be loaded (" + loaded.ErrorCode + "); rollback result: " + rollback.Code + ".",
            result.PreviousDataVersion,
            result.NewDataVersion,
            null);
    }

    private static OperationResult<DefinitionDatabaseInfo> Fail(OperationStatus status, string code, string message) =>
        new(status, null, message, code, DateTimeOffset.UtcNow, IsSimulated: false);
}
