using System.Text.Json;

namespace VehicleData.Tests;

public sealed class CoverageDocumentTests
{
    [Fact]
    public void Coverage_matrix_names_every_seed_engine_and_dtc()
    {
        var document = File.ReadAllText(RepoFiles.Find("docs", "vehicle-data", "COVERAGE_MATRIX.md"));
        using var seed = JsonDocument.Parse(
            File.ReadAllText(RepoFiles.Find("data", "vehicle-definitions", "sources", "seed_data.json")));

        var engines = seed.RootElement.GetProperty("manufacturers").EnumerateArray()
            .SelectMany(m => m.GetProperty("models").EnumerateArray())
            .SelectMany(m => m.GetProperty("variants").EnumerateArray())
            .Select(v => v.GetProperty("engine_code").GetString()!);
        var dtcs = seed.RootElement.GetProperty("dtcs").EnumerateArray()
            .Select(d => d.GetProperty("code").GetString()!);

        var missing = engines.Concat(dtcs).Where(code => !document.Contains(code, StringComparison.Ordinal)).ToList();

        Assert.Empty(missing);
    }
}
