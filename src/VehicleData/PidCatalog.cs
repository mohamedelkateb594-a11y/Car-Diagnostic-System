namespace VehicleData;

/// <summary>A PID definition as recorded in the data, with the source and its verification level.</summary>
/// <param name="DefinedMin">Lower end of the range the standard defines for the decoded value; null when not recorded.
/// This is the range the value can take, not a healthy operating range.</param>
public sealed record PidDefinition(
    int Service,
    int Pid,
    string Name,
    string? Unit,
    string Formula,
    int NumBytes,
    double? DefinedMin,
    double? DefinedMax,
    string SourceId,
    VerificationLevel Verification);

public enum PidDecodeStatus
{
    Ok,
    UnknownPid,
    WrongLength,
    FormulaFailed,
}

/// <param name="OutsideDefinedRange">True when the decoded value is outside the recorded range. The value is still
/// returned: it is a warning (wrong definition or a bad reading), never a reason to hide the reading.</param>
public sealed record PidDecodeResult(
    PidDecodeStatus Status, PidDefinition? Definition, double? Value, bool OutsideDefinedRange);

/// <summary>Lookup and decoding of PID definitions (SAE J1979 mode 01 style) from the loaded definition data.</summary>
public static class PidCatalog
{
    // A small tolerance: the recorded maximum of a rounded range (for example 99.2) is a rounded number.
    private const double RangeTolerance = 0.05;

    public static PidDefinition? Find(this VehicleDefinitionSet definitions, int service, int pid)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var row = definitions.Pids.FirstOrDefault(x => x.Service == service && x.Pid == pid);
        return row is null ? null : ToDefinition(definitions, row);
    }

    /// <summary>All PIDs ordered by service and PID, optionally only those whose name contains <paramref name="text"/>.</summary>
    public static IReadOnlyList<PidDefinition> List(this VehicleDefinitionSet definitions, string? text = null)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var filter = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        return definitions.Pids
            .Where(x => filter is null || x.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Service)
            .ThenBy(x => x.Pid)
            .Select(x => ToDefinition(definitions, x))
            .ToList();
    }

    /// <summary>Decodes the raw data bytes of a PID response. The byte count must match the definition exactly.</summary>
    public static PidDecodeResult Decode(this VehicleDefinitionSet definitions, int service, int pid, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(data);
        var definition = definitions.Find(service, pid);
        if (definition is null)
        {
            return new PidDecodeResult(PidDecodeStatus.UnknownPid, null, null, false);
        }

        if (data.Length != definition.NumBytes)
        {
            return new PidDecodeResult(PidDecodeStatus.WrongLength, definition, null, false);
        }

        if (!PidFormula.TryEvaluate(definition.Formula, data, out var value))
        {
            return new PidDecodeResult(PidDecodeStatus.FormulaFailed, definition, null, false);
        }

        return new PidDecodeResult(PidDecodeStatus.Ok, definition, value, definition.IsOutsideDefinedRange(value));
    }

    /// <summary>
    /// True when <paramref name="value"/> is outside the recorded range, or is not a finite number. False when no range is
    /// recorded: nothing can be said then.
    /// </summary>
    public static bool IsOutsideDefinedRange(this PidDefinition definition, double value)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return true;
        }

        return (definition.DefinedMin is double lo && value < lo - RangeTolerance)
               || (definition.DefinedMax is double hi && value > hi + RangeTolerance);
    }

    private static PidDefinition ToDefinition(VehicleDefinitionSet set, PidRow row) =>
        new(row.Service, row.Pid, row.Name, row.Unit, row.Formula, row.NumBytes, row.MinValue, row.MaxValue,
            row.SourceKey, set.Sources[row.SourceKey].Verification);
}
