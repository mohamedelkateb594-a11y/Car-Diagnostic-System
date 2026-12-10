namespace VehicleData.Tests;

/// <summary>
/// Temporarily sets (or, with null, removes) a process-wide environment variable and restores the ORIGINAL value on
/// Dispose. Environment variables are shared by the whole test process, so every test class that reads or changes
/// VEHICLE_DEFS_DB must be in <see cref="TestCollections.VehicleDefsEnvironment"/>, which never runs in parallel
/// with other tests.
/// </summary>
internal sealed class EnvironmentVariableScope : IDisposable
{
    private readonly string _name;
    private readonly string? _original;

    public EnvironmentVariableScope(string name, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _name = name;
        _original = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
    }

    public void Dispose() => Environment.SetEnvironmentVariable(_name, _original);
}

public static class TestCollections
{
    public const string VehicleDefsEnvironment = "VehicleDefsEnvironment";
}

/// <summary>Tests in this collection run one at a time and never concurrently with any other test.</summary>
[CollectionDefinition(TestCollections.VehicleDefsEnvironment, DisableParallelization = true)]
public sealed class VehicleDefsEnvironmentCollection;
