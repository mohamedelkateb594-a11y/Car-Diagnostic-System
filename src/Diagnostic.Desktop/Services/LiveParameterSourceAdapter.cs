using Contracts;
using Diagnostic.Core;
using Diagnostic.Presentation.Services;

namespace Diagnostic.Desktop.Services;

/// <summary>Adapts the engine's supported-parameters call to the presentation interface.</summary>
public sealed class LiveParameterSourceAdapter : ILiveParameterSource
{
    private readonly Func<Guid, string, CancellationToken, Task<OperationResult<IReadOnlyList<SupportedParameter>>>> _read;

    public LiveParameterSourceAdapter(
        Func<Guid, string, CancellationToken, Task<OperationResult<IReadOnlyList<SupportedParameter>>>> read)
        => _read = read ?? throw new ArgumentNullException(nameof(read));

    public async Task<OperationResult<IReadOnlyList<LiveParameterInfo>>> GetSupportedAsync(
        Guid sessionId, string ecuId, CancellationToken ct)
    {
        var result = await _read(sessionId, ecuId, ct);
        IReadOnlyList<LiveParameterInfo>? data = result.Data?
            .Select(item => new LiveParameterInfo(item.ParameterId, item.Name, item.Unit))
            .ToList();
        return new OperationResult<IReadOnlyList<LiveParameterInfo>>(
            result.Status, data, result.Message, result.ErrorCode, result.TimestampUtc, result.IsSimulated);
    }
}
