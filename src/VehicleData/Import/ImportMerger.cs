using System.Text.Json.Nodes;

namespace VehicleData.Import;

/// <summary>
/// Merges vehicles and trouble code definitions of a validated payload into another. ECU, PID, DID and service
/// entries are never copied: a vehicle definition says nothing about diagnostic support.
/// </summary>
internal static class ImportMerger
{
    public const string UserPrefix = "user-import:";

    private static readonly string[] OptionalVariantFields = { "engine_desc", "displacement_cc", "fuel" };

    public static string? Text(JsonNode? node, string name) => node?[name]?.GetValue<string>();

    public static IEnumerable<JsonObject> Items(JsonNode? node, string name) =>
        (node?[name] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();

    private static JsonArray Array(JsonObject node, string name)
    {
        if (node[name] is JsonArray existing) return existing;
        var created = new JsonArray();
        node[name] = created;
        return created;
    }

    private static bool Same(string? a, string? b) => string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    private static bool IsUser(JsonNode record) => Text(record, "source")?.StartsWith(UserPrefix, StringComparison.Ordinal) == true;

    public static string VehicleName(string make, string model, JsonObject v) =>
        $"{make} {model} {v["year_from"]}-{v["year_to"]?.ToString() ?? ""} {Text(v, "engine_code")} {Text(v, "market")}".Trim();

    /// <param name="mapSource">Returns the key and record under which an incoming source is stored.</param>
    public static List<ImportRow> Merge(
        JsonObject target, JsonObject incoming, ImportPolicy policy, Func<JsonObject, (string Key, JsonObject Record)> mapSource)
    {
        var rows = new List<ImportRow>();
        var incomingSources = Items(incoming, "sources").ToDictionary(s => Text(s, "key")!, StringComparer.Ordinal);

        string Source(JsonObject record)
        {
            var (key, source) = mapSource(incomingSources[Text(record, "source")!]);
            var list = Array(target, "sources");
            if (!list.OfType<JsonObject>().Any(s => Text(s, "key") == key)) list.Add((JsonNode)source);
            return key;
        }

        JsonObject Copy(JsonObject record, string? childList)
        {
            var copy = (JsonObject)record.DeepClone();
            copy.Remove("ecus");
            if (childList is not null) copy[childList] = new JsonArray();
            copy["source"] = Source(record);
            return copy;
        }

        ImportAction Resolve(JsonObject existing) => policy switch
        {
            ImportPolicy.AbortOnConflict => ImportAction.Blocked,
            ImportPolicy.ReplaceImported when IsUser(existing) => ImportAction.Replace,
            _ => ImportAction.KeptExisting,
        };

        foreach (var make in Items(incoming, "manufacturers"))
        {
            var makeName = Text(make, "name")!;
            foreach (var model in Items(make, "models"))
            {
                var modelName = Text(model, "name")!;
                var generation = Text(model, "generation") ?? string.Empty;
                foreach (var variant in Items(model, "variants"))
                {
                    var targetMake = Items(target, "manufacturers").FirstOrDefault(m => Same(Text(m, "name"), makeName));
                    var sameName = Items(targetMake, "models").Where(m => Same(Text(m, "name"), modelName)).ToList();
                    // A blank generation matches any generation, so the same vehicle is not listed twice.
                    var existing = sameName
                        .Where(m => generation.Length == 0 || string.IsNullOrEmpty(Text(m, "generation"))
                            || Text(m, "generation") == generation)
                        .SelectMany(m => Items(m, "variants"))
                        .FirstOrDefault(v => v["year_from"]!.GetValue<int>() == variant["year_from"]!.GetValue<int>()
                            && Same(Text(v, "engine_code"), Text(variant, "engine_code"))
                            && Same(Text(v, "market"), Text(variant, "market")));
                    var name = VehicleName(makeName, modelName, variant);

                    if (existing is null)
                    {
                        if (targetMake is null)
                        {
                            targetMake = Copy(make, "models");
                            Array(target, "manufacturers").Add((JsonNode)targetMake);
                        }

                        var targetModel = sameName.FirstOrDefault(m => (Text(m, "generation") ?? string.Empty) == generation);
                        if (targetModel is null)
                        {
                            targetModel = Copy(model, "variants");
                            Array(targetMake, "models").Add((JsonNode)targetModel);
                        }

                        Array(targetModel, "variants").Add((JsonNode)Copy(variant, null));
                        rows.Add(new ImportRow("vehicle", name, ImportAction.Add, string.Empty));
                        continue;
                    }

                    var differs = new List<string>();
                    if (!JsonNode.DeepEquals(existing["year_to"], variant["year_to"])) differs.Add("year_to");
                    differs.AddRange(OptionalVariantFields.Where(f => variant[f] is not null && !JsonNode.DeepEquals(existing[f], variant[f])));
                    if (differs.Count == 0)
                    {
                        rows.Add(new ImportRow("vehicle", name, ImportAction.Duplicate, string.Empty));
                        continue;
                    }

                    var action = Resolve(existing);
                    if (action == ImportAction.Replace)
                    {
                        foreach (var field in differs) existing[field] = variant[field]?.DeepClone();
                        existing["source"] = Source(variant);
                    }

                    rows.Add(new ImportRow("vehicle", name, action, string.Join(", ", differs)));
                }
            }
        }

        foreach (var dtc in Items(incoming, "dtcs"))
        {
            var code = Text(dtc, "code")!;
            var existing = Items(target, "dtcs").FirstOrDefault(d => Text(d, "code") == code);
            if (existing is null)
            {
                Array(target, "dtcs").Add((JsonNode)Copy(dtc, null));
                rows.Add(new ImportRow("dtc", code, ImportAction.Add, string.Empty));
                continue;
            }

            var same = Text(existing, "description") == Text(dtc, "description")
                && (existing["is_generic"]?.GetValue<bool>() ?? true) == (dtc["is_generic"]?.GetValue<bool>() ?? true);
            if (same)
            {
                rows.Add(new ImportRow("dtc", code, ImportAction.Duplicate, string.Empty));
                continue;
            }

            var action = Resolve(existing);
            if (action == ImportAction.Replace)
            {
                existing["description"] = Text(dtc, "description");
                existing["is_generic"] = dtc["is_generic"]?.GetValue<bool>() ?? true;
                existing["source"] = Source(dtc);
            }

            rows.Add(new ImportRow("dtc", code, action, "description"));
        }

        return rows;
    }
}
