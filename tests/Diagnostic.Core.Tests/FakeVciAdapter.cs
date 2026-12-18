using Adapters.Abstractions;
using Contracts;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DOUBLE: an adapter whose connection can be dropped and whose connects can be made to fail.</summary>
internal sealed class FakeVciAdapter : IVciAdapter
{
    private static readonly AdapterInfo Info = new("fake", "Fake adapter", "Test", "Test", "0", []);
    private int _failures;
    private int _connectCalls;
    private volatile bool _connected;

    public int ConnectCalls => Volatile.Read(ref _connectCalls);

    public OperationStatus SendStatus { get; set; } = OperationStatus.Timeout;

    public bool IsConnected => _connected;

    public void Drop() => _connected = false;

    public void FailConnects(int count) => Volatile.Write(ref _failures, count);

    public Task<IReadOnlyList<AdapterInfo>> DiscoverAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<AdapterInfo>>([Info]);

    public Task<OperationResult<bool>> ConnectAsync(string adapterId, CancellationToken ct)
    {
        Interlocked.Increment(ref _connectCalls);
        if (Volatile.Read(ref _failures) > 0)
        {
            Interlocked.Decrement(ref _failures);
            return Task.FromResult(Result(OperationStatus.TransportError, false, "unplugged", "ChannelOpenFailed"));
        }

        _connected = true;
        return Task.FromResult(Result(OperationStatus.Success, true, null, null));
    }

    public Task<OperationResult<bool>> DisconnectAsync(CancellationToken ct)
    {
        _connected = false;
        return Task.FromResult(Result(OperationStatus.Success, true, null, null));
    }

    public Task<OperationResult<byte[]>> SendAsync(byte[] request, TimeSpan timeout, CancellationToken ct) =>
        Task.FromResult(Result<byte[]>(SendStatus, null, "fake", SendStatus.ToString()));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static OperationResult<T> Result<T>(OperationStatus status, T? data, string? message, string? code) =>
        new(status, data, message, code, DateTimeOffset.UtcNow, false);
}
