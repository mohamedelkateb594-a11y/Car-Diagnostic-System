using System.Text;
using VehicleData;

namespace VehicleData.Tests;

public sealed class WmiRegistryTests
{
    // Invented TEST DATA (example.invalid, "Test Maker"), not real manufacturers.
    private const string Valid = """
        {
        "format_version": 1,
        "data_version": 1,
        "sources": [
        {"key":"test-src","title":"Invented test source","url":"https://example.invalid/wmi","license":"test only","license_reviewed":false,"verification":"sample_unverified","use":"data","reviewed_on":"2026-12-12"},
        {"key":"std-ref","title":"Structure reference","license":"facts only","verification":"standard","use":"reference_only"}
        ],
        "wmi": [
        {"wmi":"1m8","manufacturer":"Test Maker","country":"Testland","source":"test-src","retrieved_on":"2026-12-12"}
        ]
        }
        """;

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static void AssertInvalid(string json, string code = "WMI_INVALID")
    {
        var ex = Assert.Throws<VehicleDefinitionFormatException>(() => WmiRegistry.Parse(Bytes(json)));
        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public void Valid_file_is_parsed_and_lookup_normalizes_the_code()
    {
        var registry = WmiRegistry.Parse(Bytes(Valid));

        Assert.Equal(2, registry.Sources.Count);
        var entry = Assert.IsType<WmiEntry>(registry.Lookup(" 1m8 "));
        Assert.Equal("1M8", entry.Wmi);
        Assert.Equal("Test Maker", entry.Manufacturer);
        Assert.Equal("test-src", registry.GetSource(entry.SourceKey)?.Key);
        Assert.Null(registry.Lookup("ZZZ"));
        Assert.Null(registry.Lookup(null));
    }

    [Theory]
    [InlineData("\"source\":\"test-src\"", "\"source\":\"nope\"")] // row source not listed
    [InlineData("\"source\":\"test-src\"", "\"source\":\"std-ref\"")] // row from a reference_only source
    [InlineData("\"wmi\":\"1m8\"", "\"wmi\":\"IOQ\"")] // letters I, O, Q are never used
    [InlineData("\"wmi\":\"1m8\"", "\"wmi\":\"1M\"")] // not 3 characters
    [InlineData("\"license\":\"test only\",", "")] // source without licence
    [InlineData("\"url\":\"https://example.invalid/wmi\",", "")] // data source without url
    [InlineData("https://example.invalid/wmi", "http://example.invalid/wmi")] // not https
    [InlineData(",\"reviewed_on\":\"2026-12-12\"", "")] // data source without review date
    [InlineData(",\"retrieved_on\":\"2026-12-12\"", "")] // row without retrieval date
    [InlineData("\"retrieved_on\":\"2026-12-12\"", "\"retrieved_on\":\"12/12/2026\"")] // wrong date format
    [InlineData("\"verification\":\"sample_unverified\"", "\"verification\":\"great\"")] // unknown level
    [InlineData("\"manufacturer\":\"Test Maker\"", "\"manufacturer\":\"\"")] // empty manufacturer
    [InlineData("\"data_version\": 1", "\"data_version\": 0")]
    public void Invalid_variants_are_rejected(string from, string to)
    {
        Assert.Contains(from, Valid);
        AssertInvalid(Valid.Replace(from, to));
    }

    [Fact]
    public void Duplicate_wmi_is_rejected_whatever_the_case()
    {
        const string row = "{\"wmi\":\"1m8\",\"manufacturer\":\"Test Maker\",\"country\":\"Testland\",\"source\":\"test-src\",\"retrieved_on\":\"2026-12-12\"}";
        Assert.Contains(row, Valid);

        AssertInvalid(Valid.Replace(row, row + "," + row.Replace("1m8", "1M8")));
    }

    [Fact]
    public void Format_and_json_problems_have_their_own_codes()
    {
        AssertInvalid("not json", "WMI_NOT_JSON");
        AssertInvalid(Valid.Replace("\"format_version\": 1", "\"format_version\": 2"), "WMI_FORMAT_UNSUPPORTED");
        AssertInvalid("[]");
        Assert.Throws<VehicleDefinitionFormatException>(() => WmiRegistry.Parse(new byte[WmiRegistry.MaxFileBytes + 1]));
    }

    [Fact]
    public void Missing_file_is_reported()
    {
        var ex = Assert.Throws<VehicleDefinitionFormatException>(
            () => WmiRegistry.LoadFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json")));
        Assert.Equal("WMI_NOT_FOUND", ex.Code);
    }

    [Fact]
    public void The_shipped_file_is_valid_and_every_source_is_documented()
    {
        var registry = WmiRegistry.LoadFile(RepoFiles.Find("data", "vin", "vin_sources.json"));

        Assert.Contains(registry.Sources, s => s.Use == "data");
        Assert.Contains(registry.Sources, s => s.Use == "reference_only");
        Assert.All(registry.Sources, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.License));
            Assert.False(string.IsNullOrWhiteSpace(s.Title));
            if (s.Use == "data")
            {
                Assert.NotNull(s.Url);
                Assert.NotNull(s.ReviewedOn);
            }
        });
    }
}
