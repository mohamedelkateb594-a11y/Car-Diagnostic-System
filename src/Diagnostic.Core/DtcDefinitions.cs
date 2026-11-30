using System.Text.Json;

namespace Diagnostic.Core;

/// <summary>A description of one trouble code. SourceId names the data source, which carries the licence.</summary>
public sealed record DtcDefinition(string Description, string SourceId);

/// <summary>
/// Temporary, replaceable lookup of generic trouble code definitions. It is not part of the shared
/// contracts: IVehicleDefinitionRepository in API_CONTRACTS.md has no trouble code operation.
/// </summary>
public interface IDtcDefinitionSource
{
    /// <summary>Null means that no definition is known. Manufacturer-specific definitions are never returned.</summary>
    ValueTask<DtcDefinition?> FindGenericAsync(string code, CancellationToken ct);
}

/// <summary>
/// Reads the "sources" and "dtcs" arrays of a vehicle database data file (Developer B,
/// data/vehicle-definitions/sources). Only generic codes from sources marked cross_checked or verified are
/// kept, which matches that database's "confirmed only" filter. No data is built into this assembly.
/// Check the licence of each source before distributing a data file.
/// </summary>
public sealed class JsonDtcDefinitionSource : IDtcDefinitionSource
{
    private readonly IReadOnlyDictionary<string, DtcDefinition> _definitions;

    private JsonDtcDefinitionSource(IReadOnlyDictionary<string, DtcDefinition> definitions) =>
        _definitions = definitions;

    /// <exception cref="InvalidDataException">The document is not a valid data file.</exception>
    public static JsonDtcDefinitionSource Load(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            return new JsonDtcDefinitionSource(Read(document.RootElement));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException($"Invalid trouble code data: {ex.Message}", ex);
        }
    }

    public ValueTask<DtcDefinition?> FindGenericAsync(string code, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(code);
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_definitions.GetValueOrDefault(code));
    }

    private static Dictionary<string, DtcDefinition> Read(JsonElement root)
    {
        var confirmed = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var source in root.GetProperty("sources").EnumerateArray())
        {
            // A source without a recorded licence is rejected, not silently used.
            _ = Text(source, "license");
            var verification = Text(source, "verification");
            confirmed[Text(source, "key")] = verification is "cross_checked" or "verified";
        }

        var definitions = new Dictionary<string, DtcDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var dtc in root.GetProperty("dtcs").EnumerateArray())
        {
            var code = Text(dtc, "code");
            var sourceId = Text(dtc, "source");
            if (!confirmed.TryGetValue(sourceId, out var isConfirmed))
            {
                throw new InvalidDataException($"Code {code} refers to an unknown source '{sourceId}'.");
            }

            var isGeneric = !dtc.TryGetProperty("is_generic", out var flag) || flag.GetBoolean();
            if (!isGeneric || !isConfirmed)
            {
                continue;
            }

            if (!definitions.TryAdd(code, new DtcDefinition(Text(dtc, "description"), sourceId)))
            {
                throw new InvalidDataException($"Code {code} is defined twice.");
            }
        }

        return definitions;
    }

    private static string Text(JsonElement item, string name)
    {
        var value = item.GetProperty(name).GetString();
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException($"'{name}' is empty.")
            : value;
    }
}
