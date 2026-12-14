using Contracts;

namespace VehicleData.Diagnostics;

/// <summary>
/// One object for the screens: the application's <see cref="IDiagnosticService"/> (the bus work, owned by the diagnostic
/// engine) together with the shared <see cref="VehicleDataService"/> (the definitions). It adds no protocol logic. The
/// vehicle picked with <see cref="VehicleSelectionService"/> is passed as <see cref="VehicleSelection"/> (see
/// <see cref="VehicleSelection.From"/>). Everything it returns is real service output or simulated service output, as
/// flagged by IsSimulated; nothing has been tested on a real vehicle.
/// </summary>
public sealed class VehicleDiagnosticsService
{
    private readonly IDiagnosticService _diagnostics;
    private readonly VehicleDataService _data;
    private readonly LiveDataOptions? _liveOptions;

    public VehicleDiagnosticsService(IDiagnosticService diagnostics, VehicleDataService data, LiveDataOptions? liveOptions = null)
    {
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _liveOptions = liveOptions;
    }

    /// <summary>Which ECUs answer, with their definitions, and which defined ECUs did not answer.</summary>
    public Task<EcuDiscoveryReport> DiscoverEcusAsync(Guid sessionId, VehicleSelection? vehicle, CancellationToken ct) =>
        EcuDiscovery.DiscoverAsync(_diagnostics, sessionId, _data.Definitions, vehicle, ct);

    /// <summary>A new live data engine (own history). Its values are tied to the definitions loaded at the time of each poll.</summary>
    public LiveDataEngine CreateLiveDataEngine(LiveDataOptions? options = null) =>
        new(_diagnostics, _data, options ?? _liveOptions);

    /// <summary>Trouble codes of one ECU, explained, with the freeze frame of each code when the ECU has one.</summary>
    public Task<DtcDiagnosticReport> ReadDtcsAsync(
        Guid sessionId, string ecuId, DtcReadOptions? options, CancellationToken ct) =>
        DtcDiagnostics.ReadAsync(_diagnostics, sessionId, ecuId, _data.Definitions, options, ct);
}
