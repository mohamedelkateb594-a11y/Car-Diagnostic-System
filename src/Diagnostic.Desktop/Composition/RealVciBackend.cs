using Adapters.Abstractions;
using Adapters.Vci;
using Adapters.Vci.Simulated;
using Contracts;
using Diagnostic.Core;

namespace Diagnostic.Desktop.Composition;

/// <summary>
/// The real connection layer: SocketCAN interfaces (Linux) and the SIMULATED Mock VCI devices, behind one
/// <see cref="AutoCanVciAdapter"/>, with connection logging and supervision (reconnect). Selected with the
/// environment variable CARDIAG_BACKEND=vci. Further device families (SLCAN serial adapters, J2534) are added as
/// <see cref="ICanChannelSourceProvider"/>s in <see cref="CreateProviders"/>; nothing else changes.
/// Windows has no real provider yet, so there only the Mock VCI devices are listed.
/// </summary>
public sealed class RealVciBackend : IDiagnosticBackend
{
    private readonly VciConnectionManager _manager;
    private readonly DiagnosticService _service;

    public RealVciBackend()
    {
        Log = new ConnectionLog();
        Mock = new MockCanProvider();
        _manager = new VciConnectionManager(new LoggingVciAdapter(new AutoCanVciAdapter(CreateProviders(Mock)), Log));
        Supervisor = new VciSupervisor(_manager, Log);
        SupervisedAdapter = new SupervisedVciAdapter(_manager, Supervisor);
        _service = new DiagnosticService(_manager);
    }

    public ConnectionLog Log { get; }

    public VciSupervisor Supervisor { get; }

    public SupervisedVciAdapter SupervisedAdapter { get; }

    public MockCanProvider Mock { get; }

    /// <summary>The connection manager shared by the diagnostic service and the clear service (one session, one lock).</summary>
    public VciConnectionManager Connection => _manager;

    public string DisplayName => "Real VCI layer (SocketCAN + simulated Mock VCI)";

    public IVciAdapter Adapter => SupervisedAdapter;

    public IDiagnosticService Diagnostics => _service;

    public async ValueTask DisposeAsync()
    {
        await Supervisor.DisposeAsync().ConfigureAwait(false);
        await _manager.DisposeAsync().ConfigureAwait(false);
    }

    private static ICanChannelSourceProvider[] CreateProviders(MockCanProvider mock) =>
    [
        new SocketCanProvider(),
        mock,
    ];
}
