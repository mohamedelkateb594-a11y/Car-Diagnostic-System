using Adapters.Abstractions;
using Contracts;

namespace Diagnostic.Core;

/// <summary>
/// The <see cref="IVciAdapter"/> that the UI uses when connections are supervised. Connecting and disconnecting go
/// through the <see cref="VciSupervisor"/>, so a lost connection is noticed, retried and logged. Like
/// <see cref="ManagedVciAdapter"/> it shares one connection with <see cref="DiagnosticService"/>.
/// </summary>
public sealed class SupervisedVciAdapter : IVciAdapter
{
    private readonly VciConnectionManager _manager;
    private readonly VciSupervisor _supervisor;
    private string? _currentAdapterId;

    public SupervisedVciAdapter(VciConnectionManager manager, VciSupervisor supervisor)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(supervisor);
        _manager = manager;
        _supervisor = supervisor;
    }

    /// <summary>The device that was connected last and not disconnected on purpose; null when there is none.</summary>
    public string? CurrentAdapterId => Volatile.Read(ref _currentAdapterId);

    public bool IsConnected => _manager.IsConnected;

    /// <summary>A failed discovery throws, as for <see cref="ManagedVciAdapter"/>.</summary>
    public async Task<IReadOnlyList<AdapterInfo>> DiscoverAsync(CancellationToken ct)
    {
        var result = await _manager.DiscoverAsync(ct).ConfigureAwait(false);
        if (result.Data is not null)
        {
            return result.Data;
        }

        ct.ThrowIfCancellationRequested();
        throw new InvalidOperationException($"{result.Status}: {result.Message}");
    }

    public async Task<OperationResult<bool>> ConnectAsync(string adapterId, CancellationToken ct)
    {
        var result = await _supervisor.ConnectAsync(adapterId, ct).ConfigureAwait(false);
        if (result.Status == OperationStatus.Success)
        {
            Volatile.Write(ref _currentAdapterId, adapterId);
        }

        return new OperationResult<bool>(
            result.Status,
            result.Status == OperationStatus.Success,
            result.Message,
            result.ErrorCode,
            result.TimestampUtc,
            result.IsSimulated);
    }

    public Task<OperationResult<bool>> DisconnectAsync(CancellationToken ct)
    {
        Volatile.Write(ref _currentAdapterId, null);
        return _supervisor.DisconnectAsync(ct);
    }

    /// <summary>Always refused: requests go through the diagnostic core, which only sends read services.</summary>
    public Task<OperationResult<byte[]>> SendAsync(byte[] request, TimeSpan timeout, CancellationToken ct)
    {
        var simulated = _manager.ConnectedAdapter?.DisplayName
            .Contains("SIMULATED", StringComparison.OrdinalIgnoreCase) ?? false;
        return Task.FromResult(Results.Fail<byte[]>(
            OperationStatus.Unsupported,
            "RawAccessNotAllowed",
            "Use IDiagnosticService for diagnostic requests.",
            _manager.Time,
            simulated));
    }

    /// <summary>Stops the supervision and releases the connection. The manager keeps ownership of the adapter.</summary>
    public async ValueTask DisposeAsync()
    {
        await _supervisor.DisposeAsync().ConfigureAwait(false);
        await _manager.DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
    }
}
