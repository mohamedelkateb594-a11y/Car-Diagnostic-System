using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VehicleData.Tests;

/// <summary>The coverage matrix must say exactly what the seed data holds: same rows, years, codes and counts.</summary>
public sealed class CoverageDocumentTests
{
    private static string[] Document() =>
        File.ReadAllLines(RepoFiles.Find("docs", "vehicle-data", "COVERAGE_MATRIX.md"));

    private static JsonElement Seed()
    {
        using var seed = JsonDocument.Parse(
            File.ReadAllText(RepoFiles.Find("data", "vehicle-definitions", "sources", "seed_data.json")));
        return seed.RootElement.Clone();
    }

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;

    // Table body rows of one section, without the header and separator rows.
    private static List<string[]> Table(string heading) =>
        Document()
            .SkipWhile(line => !line.StartsWith(heading, StringComparison.Ordinal))
            .Skip(1)
            .TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal))
            .Where(line => line.StartsWith('|'))
            .Skip(2)
            .Select(line => line.Trim('|').Split('|').Select(cell => cell.Trim()).ToArray())
            .ToList();

    private static IEnumerable<string> Sorted(IEnumerable<string> values) => values.Order(StringComparer.Ordinal);

    [Fact]
    public void Vehicle_rows_match_the_seed_including_years_and_engine_codes()
    {
        var expected =
            from make in Seed().GetProperty("manufacturers").EnumerateArray()
            from model in make.GetProperty("models").EnumerateArray()
            from v in model.GetProperty("variants").EnumerateArray()
            let to = v.GetProperty("year_to")
            let years = to.ValueKind == JsonValueKind.Null
                ? $"{v.GetProperty("year_from").GetInt32()} onwards"
                : $"{v.GetProperty("year_from").GetInt32()}-{to.GetInt32()}"
            let market = v.TryGetProperty("market", out var m) ? m.GetString()! : "not recorded"
            select string.Join(
                " | ",
                Text(make, "name"), $"{Text(model, "name")} ({Text(model, "generation")})", years,
                Text(v, "engine_code"), Text(v, "engine_desc"), Text(v, "fuel"), market, $"`{Text(v, "source")}`");

        var actual = Table("## Vehicles").Select(cells => string.Join(" | ", cells));

        Assert.Equal(Sorted(expected), Sorted(actual));
    }

    [Fact]
    public void Diagnostic_counts_and_codes_match_the_seed()
    {
        var seed = Seed();
        var rows = Table("## Diagnostic definitions").ToDictionary(c => c[0], c => (Count: int.Parse(c[1], CultureInfo.InvariantCulture), Content: c[2]));
        List<JsonElement> Items(string name) => seed.GetProperty(name).EnumerateArray().ToList();

        Assert.Equal(Items("generic_ecus").Count, rows["Generic ECU addresses"].Count);

        foreach (var (kind, generic) in new[] { ("Generic DTCs", true), ("Manufacturer-dependent DTCs", false) })
        {
            var expected = Items("dtcs")
                .Where(d => (!d.TryGetProperty("is_generic", out var g) || g.GetBoolean()) == generic)
                .Select(d => Text(d, "code"))
                .ToList();
            var listed = Regex.Matches(rows[kind].Content, @"\b[PCBU][0-9A-F]{4}\b").Select(m => m.Value);
            Assert.Equal(expected.Count, rows[kind].Count);
            Assert.Equal(Sorted(expected), Sorted(listed));
        }

        // "0x04-0x07, 0x1F" expands to 4,5,6,7,31.
        var pids = rows["Mode 01 PIDs"].Content.Split(',').SelectMany(part =>
        {
            var ends = part.Split('-').Select(x => Convert.ToInt32(x.Trim(), 16)).ToArray();
            return Enumerable.Range(ends[0], ends[^1] - ends[0] + 1);
        }).ToList();
        Assert.Equal(Items("pids").Count, rows["Mode 01 PIDs"].Count);
        Assert.Equal(Items("pids").Select(p => p.GetProperty("pid").GetInt32()).Order(), pids.Order());

        Assert.Equal(Items("dids").Count, rows["UDS DIDs"].Count);
        Assert.Equal(
            Sorted(Items("dids").Select(d => d.GetProperty("did").GetInt32().ToString("X4", CultureInfo.InvariantCulture))),
            Sorted(rows["UDS DIDs"].Content.Split(',').Select(x => x.Trim())));

        var services = Items("services");
        int obd = services.Count(s => Text(s, "protocol_family") == "OBD");
        int uds = services.Count(s => Text(s, "protocol_family") == "UDS");
        Assert.Equal(services.Count, rows["Service identifiers"].Count);
        Assert.Equal($"{obd} OBD, {uds} UDS", rows["Service identifiers"].Content);
    }
}
