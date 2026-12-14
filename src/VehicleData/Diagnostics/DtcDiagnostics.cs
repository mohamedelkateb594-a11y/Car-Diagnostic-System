using Contracts;

namespace VehicleData.Diagnostics;

public enum DtcDescriptionSource
{
    None,

    /// <summary>The diagnostic service returned the description (for example the ECU or the engine's own table).</summary>
    Service,

    /// <summary>The recorded definition in the definition data (generic codes only).</summary>
    Definitions,
}

public enum FreezeFrameState
{
    /// <summary>Not asked for: switched off, or more codes than <see cref="DtcReadOptions.MaxFreezeFrames"/>.</summary>
    NotRequested,

    Available,

    /// <summary>The ECU has no frame for this code (or only one triggered by another code, which is not linked).</summary>
    NotStored,

    /// <summary>The diagnostic service does not provide freeze frames.</summary>
    NotSupported,

    Failed,
}

public sealed record FreezeFrameDetails(
    string? TriggerDtc, DateTimeOffset? CapturedAtUtc, IReadOnlyList<LiveReading> Values, bool IsSimulated);

/// <param name="Record">Exactly what the service returned.</param>
/// <param name="Explanation">Structure of the code and the recorded definition; null for a code that is not in the
/// P, B, C, U format.</param>
/// <param name="DisplayDescription">The service's description when it has one, otherwise the recorded definition; null
/// when there is neither. Never invented.</param>
public sealed record DiagnosedDtc(
    DtcRecord Record,
    DtcExplanation? Explanation,
    string? DisplayDescription,
    DtcDescriptionSource DescriptionSource,
    FreezeFrameState FreezeFrameState,
    FreezeFrameDetails? FreezeFrame,
    string? FreezeFrameErrorCode);

public sealed record DtcReadOptions
{
    public bool IncludeFreezeFrames { get; init; } = true;

    /// <summary>At most this many freeze frame requests per read: each one is a bus request.</summary>
    public int MaxFreezeFrames { get; init; } = 20;
}

public sealed record DtcDiagnosticReport(
    OperationStatus Status,
    string? ErrorCode,
    string? Message,
    IReadOnlyList<DiagnosedDtc> Dtcs,
    bool IsSimulated,
    bool DefinitionsLoaded);

/// <summary>
/// Trouble codes on top of <see cref="IDiagnosticService.ReadDtcsAsync"/> and <see cref="IDiagnosticService.ReadFreezeFrameAsync"/>
/// (which do the bus work): explains each code, fills a missing description from the recorded definition, and links a
/// freeze frame to the code that triggered it. One failing freeze frame does not hide the codes.
/// </summary>
public static class DtcDiagnostics
{
    public static async Task<DtcDiagnosticReport> ReadAsync(
        IDiagnosticService service,
        Guid sessionId,
        string ecuId,
        VehicleDefinitionSet? definitions,
        DtcReadOptions? options,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(service);
        var settings = options ?? new DtcReadOptions();
        if (string.IsNullOrWhiteSpace(ecuId))
        {
            return Failed(OperationStatus.Failed, "INVALID_ARGUMENT", "An ECU id is required.", false, definitions);
        }

        OperationResult<IReadOnlyList<DtcRecord>> result;
        try
        {
            result = await service.ReadDtcsAsync(sessionId, ecuId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Failed(OperationStatus.Failed, "DTC_READ_FAILED", ex.Message, false, definitions);
        }

        var usable = result.Status is OperationStatus.Success or OperationStatus.PartialSuccess;
        if (!usable || result.Data is null)
        {
            var status = usable ? OperationStatus.Failed : result.Status;
            return Failed(status, result.ErrorCode ?? "DTC_READ_FAILED", result.Message, result.IsSimulated, definitions);
        }

        var diagnosed = new List<DiagnosedDtc>();
        var framesAsked = 0;
        foreach (var record in result.Data)
        {
            var explanation = definitions.Explain(record.Code);
            var (description, source) = Describe(record, explanation);

            var state = FreezeFrameState.NotRequested;
            FreezeFrameDetails? frame = null;
            string? frameError = null;
            if (settings.IncludeFreezeFrames && framesAsked < settings.MaxFreezeFrames)
            {
                framesAsked++;
                (state, frame, frameError) = await ReadFrameAsync(service, sessionId, ecuId, record.Code, definitions, ct)
                    .ConfigureAwait(false);
            }

            diagnosed.Add(new DiagnosedDtc(record, explanation, description, source, state, frame, frameError));
        }

        return new DtcDiagnosticReport(
            result.Status, result.ErrorCode, result.Message, diagnosed, result.IsSimulated, definitions is not null);
    }

    private static DtcDiagnosticReport Failed(
        OperationStatus status, string code, string? message, bool simulated, VehicleDefinitionSet? definitions) =>
        new(status, code, message, Array.Empty<DiagnosedDtc>(), simulated, definitions is not null);

    private static (string?, DtcDescriptionSource) Describe(DtcRecord record, DtcExplanation? explanation)
    {
        if (!string.IsNullOrWhiteSpace(record.Description))
        {
            return (record.Description, DtcDescriptionSource.Service);
        }

        return string.IsNullOrWhiteSpace(explanation?.Definition)
            ? (null, DtcDescriptionSource.None)
            : (explanation.Definition, DtcDescriptionSource.Definitions);
    }

    private static async Task<(FreezeFrameState, FreezeFrameDetails?, string?)> ReadFrameAsync(
        IDiagnosticService service,
        Guid sessionId,
        string ecuId,
        string code,
        VehicleDefinitionSet? definitions,
        CancellationToken ct)
    {
        OperationResult<FreezeFrameRecord?> result;
        try
        {
            result = await service.ReadFreezeFrameAsync(sessionId, ecuId, code, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return (FreezeFrameState.Failed, null, "FREEZE_READ_FAILED");
        }

        if (result.Status == OperationStatus.Unsupported)
        {
            return (FreezeFrameState.NotSupported, null, result.ErrorCode);
        }

        if (result.Status is not (OperationStatus.Success or OperationStatus.PartialSuccess))
        {
            return (FreezeFrameState.Failed, null, result.ErrorCode ?? "FREEZE_READ_FAILED");
        }

        var frame = result.Data;
        if (frame is null)
        {
            return (FreezeFrameState.NotStored, null, null);
        }

        // A frame triggered by another code belongs to that code, not to this one.
        if (!string.IsNullOrWhiteSpace(frame.DtcCode)
            && !string.Equals(frame.DtcCode.Trim(), code.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return (FreezeFrameState.NotStored, null, null);
        }

        var values = frame.Values.Select(p => LiveReadingEnricher.Enrich(p, definitions)).ToList();
        var simulated = result.IsSimulated || frame.Values.Any(p => p.IsSimulated);
        return (FreezeFrameState.Available, new FreezeFrameDetails(frame.DtcCode, frame.CapturedAtUtc, values, simulated), null);
    }
}

/// <param name="Cleared">Codes that were present before and are gone.</param>
/// <param name="StillPresent">Codes that were present before and are still there (for example a code that comes back at
/// once, or one that cannot be cleared).</param>
/// <param name="NewlyAppeared">Codes that were not there before.</param>
/// <param name="AllCleared">True only when nothing is still present and nothing new appeared.</param>
public sealed record DtcClearOutcome(
    IReadOnlyList<string> Cleared,
    IReadOnlyList<string> StillPresent,
    IReadOnlyList<string> NewlyAppeared,
    bool AllCleared);

/// <summary>
/// Verifies a clear by comparing two reads: the clear request itself is not part of the diagnostic contract yet, so it
/// is made by whoever adds it; this decides from the codes read before and after whether the clear really worked.
/// An accepted clear request is not proof: only the second read is.
/// </summary>
public static class DtcClearCheck
{
    public static DtcClearOutcome Compare(IReadOnlyList<DtcRecord> before, IReadOnlyList<DtcRecord> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var was = Codes(before);
        var now = Codes(after);
        var cleared = was.Where(c => !now.Contains(c)).ToList();
        var still = was.Where(now.Contains).ToList();
        var added = now.Where(c => !was.Contains(c)).ToList();
        return new DtcClearOutcome(cleared, still, added, still.Count == 0 && added.Count == 0);
    }

    private static List<string> Codes(IReadOnlyList<DtcRecord> records) =>
        records
            .Select(r => r.Code.Trim().ToUpperInvariant())
            .Where(c => c.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();
}
