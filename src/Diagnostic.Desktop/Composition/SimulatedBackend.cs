using Adapters.Abstractions;
using Adapters.Mock;
using Contracts;
using Diagnostic.Core;

namespace Diagnostic.Desktop.Composition;

/// <summary>
/// Developer A's real Core running over the SIMULATED adapter (src/Adapters.Mock).
/// Per src/Diagnostic.Core/README.md the IVciAdapter given to the UI must be ManagedAdapter,
/// which shares one connection with the service.
/// Nothing here talks to hardware. A real VCI backend replaces this class (and only this class).
/// </summary>
public sealed class SimulatedBackend : IDiagnosticBackend
{
    private readonly MockDiagnosticService _service = new();

    public SimulatedBackend()
    {
        // The mock adapter answers freeze-frame requests with "service not supported" by default.
        // The engine ships a sample frame (trigger P0300) for exactly this purpose; use it so the
        // freeze frame screen has simulated data to show. Still simulated: every result is flagged.
        _service.Adapter.ResponseOverride = SimulatedFreezeFrame.Sample.Respond;
    }

    public string DisplayName => "Simulated engine (Adapters.Mock)";

    public IVciAdapter Adapter => _service.ManagedAdapter;

    public IDiagnosticService Diagnostics => _service;

    /// <summary>The same connection manager used by the diagnostic service; clear requests share its session and lock.</summary>
    public VciConnectionManager Connection => _service.Connection;

    public ValueTask DisposeAsync() => _service.DisposeAsync();
}
