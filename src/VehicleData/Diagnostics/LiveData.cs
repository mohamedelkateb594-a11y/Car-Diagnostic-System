using System.Runtime.CompilerServices;
using Contracts;

namespace VehicleData.Diagnostics;

/// <summary>A value returned by the diagnostic service, with what the definition data says about that parameter.</summary>
/// <param name="Definition">Null when no definition data is loaded or it has no such PID.</param>
/// <param name="OutsideDefinedRange">Null when there is no recorded range to compare with. True is a warning (bad
/// reading or wrong definition); the value is shown anyway. The range is the one the standard defines for the value,
/// not a healthy operating range.</param>
public sealed record LiveReading(LiveDataPoint Point, PidDefinition? Definition, bool? OutsideDefinedRange);

/// <summary>One poll. <see cref="Readings"/> holds what arrived; <see cref="MissingParameterIds"/> what was asked and did not.</summary>
/// <param name="Status">Success: everything arrived. PartialSuccess: some values arrived. Otherwise a failure; see
/// <paramref name="ErrorCode"/>.</param>
public sealed record LiveDataSnapshot(
    DateTimeOffset TimestampUtc,
    OperationStatus Status,
    string? ErrorCode,
    string? Message,
    IReadOnlyList<LiveReading> Readings,
    IReadOnlyList<string> MissingParameterIds,
    bool IsSimulated);

public readonly record struct LiveSample(DateTimeOffset TimestampUtc, double Value);

public sealed record LiveDataOptions
{
    /// <summary>Split a request into groups of this many parameters. Null = one request with all of them. The limit the
    /// connected service and vehicle accept is not known here, so no default is assumed.</summary>
    public int? MaxParametersPerRequest { get; init; }

    /// <summary>Values kept per parameter for charts.</summary>
    public int HistoryCapacity { get; init; } = 600;

    /// <summary>A stream stops after this many polls in a row that returned no value.</summary>
    public int MaxConsecutiveFailures { get; init; } = 5;

    /// <summary>The shortest time between two polls of a stream.</summary>
    public TimeSpan MinInterval { get; init; } = TimeSpan.FromMilliseconds(50);
}

/// <summary>Recent values per parameter, ready for a live chart. Safe to read while a stream is adding to it.</summary>
public sealed class LiveDataHistory
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Queue<LiveSample>> _series = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _capacity;

    public LiveDataHistory(int capacityPerParameter)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacityPerParameter);
        _capacity = capacityPerParameter;
    }

    public IReadOnlyList<string> ParameterIds
    {
        get
        {
            lock (_gate)
            {
                return _series.Keys.ToArray();
            }
        }
    }

    public void Add(IEnumerable<LiveDataPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        lock (_gate)
        {
            foreach (var point in points)
            {
                if (!_series.TryGetValue(point.ParameterId, out var queue))
                {
                    queue = new Queue<LiveSample>();
                    _series[point.ParameterId] = queue;
                }

                queue.Enqueue(new LiveSample(point.TimestampUtc, point.Value));
                while (queue.Count > _capacity)
                {
                    queue.Dequeue();
                }
            }
        }
    }

    /// <summary>Oldest first. A copy: it does not change while the caller reads it.</summary>
    public IReadOnlyList<LiveSample> GetSeries(string parameterId)
    {
        lock (_gate)
        {
            return _series.TryGetValue(parameterId, out var queue) ? queue.ToArray() : Array.Empty<LiveSample>();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _series.Clear();
        }
    }
}

/// <summary>
/// Live data on top of <see cref="IDiagnosticService.ReadLiveDataAsync"/> (which does the bus work and returns decoded,
/// unit-tagged values): polls many parameters, splits requests when asked, keeps a bounded history for charts, and ties
/// each value to its PID definition. A failed poll is reported in the snapshot and never throws; a stream survives
/// failed polls until <see cref="LiveDataOptions.MaxConsecutiveFailures"/> polls in a row return nothing.
/// </summary>
public sealed class LiveDataEngine
{
    private readonly IDiagnosticService _service;
    private readonly Func<VehicleDefinitionSet?> _definitions;
    private readonly LiveDataOptions _options;
    private readonly TimeProvider _clock;

    public LiveDataEngine(
        IDiagnosticService service,
        Func<VehicleDefinitionSet?> definitions,
        LiveDataOptions? options = null,
        TimeProvider? clock = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _options = options ?? new LiveDataOptions();
        _clock = clock ?? TimeProvider.System;
        History = new LiveDataHistory(_options.HistoryCapacity);
    }

    /// <summary>Uses whatever definition data the service has loaded at the time of each poll (it may change after an update).</summary>
    public LiveDataEngine(
        IDiagnosticService service,
        VehicleDataService data,
        LiveDataOptions? options = null,
        TimeProvider? clock = null)
        : this(service, DefinitionsOf(data), options, clock)
    {
    }

    public LiveDataHistory History { get; }

    /// <summary>One poll of the given parameters of one ECU. Never throws except when <paramref name="ct"/> is cancelled.</summary>
    public async Task<LiveDataSnapshot> ReadOnceAsync(
        Guid sessionId, string ecuId, IReadOnlyList<string> parameterIds, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        if (string.IsNullOrWhiteSpace(ecuId))
        {
            return Failure(now, OperationStatus.Failed, "INVALID_ARGUMENT", "An ECU id is required.", false);
        }

        var ids = (parameterIds ?? Array.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (ids.Count == 0)
        {
            return Failure(now, OperationStatus.Failed, "INVALID_ARGUMENT", "At least one parameter id is required.", false);
        }

        var chunkSize = _options.MaxParametersPerRequest is int limit && limit > 0 ? limit : ids.Count;
        var points = new List<LiveDataPoint>();
        var failedRequests = 0;
        var simulated = false;
        OperationStatus? failureStatus = null;
        string? failureCode = null;
        string? failureMessage = null;

        foreach (var chunk in ids.Chunk(chunkSize))
        {
            OperationResult<IReadOnlyList<LiveDataPoint>> result;
            try
            {
                result = await _service.ReadLiveDataAsync(sessionId, ecuId, chunk, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failedRequests++;
                failureStatus ??= OperationStatus.Failed;
                failureCode ??= "LIVE_READ_FAILED";
                failureMessage ??= ex.Message;
                continue;
            }

            simulated |= result.IsSimulated;
            var usable = result.Status is OperationStatus.Success or OperationStatus.PartialSuccess;
            if (usable && result.Data is not null)
            {
                points.AddRange(result.Data);
            }
            else
            {
                failedRequests++;
                failureStatus ??= usable ? OperationStatus.Failed : result.Status;
                failureCode ??= result.ErrorCode ?? "LIVE_READ_FAILED";
                failureMessage ??= result.Message;
            }
        }

        simulated |= points.Any(p => p.IsSimulated);
        var missing = ids
            .Where(id => !points.Any(p => string.Equals(p.ParameterId, id, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (points.Count == 0)
        {
            return new LiveDataSnapshot(
                now,
                failureStatus ?? OperationStatus.Failed,
                failureCode ?? "NO_DATA",
                failureMessage ?? "The service returned no values.",
                Array.Empty<LiveReading>(),
                missing,
                simulated);
        }

        History.Add(points);
        var definitions = _definitions();
        var readings = points.Select(p => LiveReadingEnricher.Enrich(p, definitions)).ToList();
        var complete = failedRequests == 0 && missing.Count == 0;
        return new LiveDataSnapshot(
            now,
            complete ? OperationStatus.Success : OperationStatus.PartialSuccess,
            complete ? null : failedRequests > 0 ? failureCode : "MISSING_PARAMETERS",
            complete ? null : failedRequests > 0 ? failureMessage : "Some parameters did not return a value.",
            readings,
            missing,
            simulated);
    }

    /// <summary>
    /// Polls until cancelled. Yields every snapshot, including failed ones, so a screen can show the problem. After
    /// <see cref="LiveDataOptions.MaxConsecutiveFailures"/> polls in a row with no value it yields a final failed snapshot
    /// (LIVE_STOPPED_AFTER_FAILURES) and ends. Cancelling ends it without an exception.
    /// </summary>
    public async IAsyncEnumerable<LiveDataSnapshot> StreamAsync(
        Guid sessionId,
        string ecuId,
        IReadOnlyList<string> parameterIds,
        TimeSpan interval,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var delay = interval < _options.MinInterval ? _options.MinInterval : interval;
        var failuresInARow = 0;

        while (!ct.IsCancellationRequested)
        {
            LiveDataSnapshot? snapshot = null;
            try
            {
                snapshot = await ReadOnceAsync(sessionId, ecuId, parameterIds, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

            if (snapshot is null)
            {
                yield break;
            }

            yield return snapshot;

            if (snapshot.Readings.Count == 0)
            {
                failuresInARow++;
                if (failuresInARow >= Math.Max(1, _options.MaxConsecutiveFailures))
                {
                    yield return Failure(
                        _clock.GetUtcNow(),
                        OperationStatus.Failed,
                        "LIVE_STOPPED_AFTER_FAILURES",
                        "Live data stopped: " + failuresInARow + " polls in a row returned no value.",
                        snapshot.IsSimulated);
                    yield break;
                }
            }
            else
            {
                failuresInARow = 0;
            }

            var cancelled = false;
            try
            {
                await Task.Delay(delay, _clock, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }

            if (cancelled)
            {
                yield break;
            }
        }
    }

    private static LiveDataSnapshot Failure(
        DateTimeOffset now, OperationStatus status, string code, string message, bool simulated) =>
        new(now, status, code, message, Array.Empty<LiveReading>(), Array.Empty<string>(), simulated);

    private static Func<VehicleDefinitionSet?> DefinitionsOf(VehicleDataService data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return () => data.Definitions;
    }
}

internal static class LiveReadingEnricher
{
    public static LiveReading Enrich(LiveDataPoint point, VehicleDefinitionSet? definitions)
    {
        PidDefinition? definition = null;
        if (definitions is not null && DiagnosticIds.TryParsePid(point.ParameterId, out var service, out var pid))
        {
            definition = definitions.Find(service, pid);
        }

        bool? outside = definition is null || (definition.DefinedMin is null && definition.DefinedMax is null)
            ? null
            : definition.IsOutsideDefinedRange(point.Value);
        return new LiveReading(point, definition, outside);
    }
}
