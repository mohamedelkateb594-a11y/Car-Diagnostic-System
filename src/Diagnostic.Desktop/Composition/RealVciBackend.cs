using Adapters.Abstractions;
using Adapters.Vci;
using Adapters.Vci.J2534;
using Adapters.Vci.Simulated;
using Contracts;
using Diagnostic.Core;

namespace Diagnostic.Desktop.Composition;

/// <summary>
/// The real connection layer: SocketCAN interfaces (Linux), J2534 PassThru drivers (Windows) and the SIMULATED
/// Mock VCI devices, behind one <see cref="AutoCanVciAdapter"/>, with connection logging and supervision (reconnect).
/// Selected with the environment variable CARDIAG_BACKEND=vci. Further device families (SLCAN serial adapters) are
/// added as <see cref="ICanChannelSourceProvider"/>s in <see cref="CreateProviders"/>; nothing else changes.
/// J2534 devices are listed as "not verified on hardware": no real driver or vehicle has been used with this code.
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

    /// <summary>The connection manager shared by the service and by Clear DTC, so both use one session and one lock.</summary>
    public VciConnectionManager Connection => _manager;

    public string DisplayName => "Real VCI layer (SocketCAN + J2534 + simulated Mock VCI)";

    public IVciAdapter Adapter => SupervisedAdapter;

    public IDiagnosticService Diagnostics => _service;

    public async ValueTask DisposeAsync()
    {
        await Supervisor.DisposeAsync().ConfigureAwait(false);
        await _manager.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>The hardware families of this build (<see cref="DefaultCanProviders"/>) plus the SIMULATED Mock VCI.</summary>
    public static IReadOnlyList<ICanChannelSourceProvider> CreateProviders(MockCanProvider mock, J2534Options? j2534 = null) =>
    [
        .. DefaultCanProviders.Create(j2534),
        mock,
    ];
}
