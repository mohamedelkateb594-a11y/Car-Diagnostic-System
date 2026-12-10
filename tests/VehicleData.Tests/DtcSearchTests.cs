using VehicleData;

namespace VehicleData.Tests;

public sealed class DtcSearchTests
{
    private static VehicleDefinitionSet Seed()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "data", "vehicle-definitions", "sources", "seed_data.json");
            if (File.Exists(candidate)) return VehicleDefinitionLoader.LoadFile(candidate);
            dir = dir.Parent;
        }
        throw new FileNotFoundException("seed_data.json not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void Code_prefix_is_case_insensitive()
    {
        var results = Seed().SearchDtcs(" p030 ");

        Assert.Contains(results, r => r.Code == "P0300");
    }

    [Fact]
    public void Description_text_finds_the_code()
    {
        var set = Seed();
        var misfire = Assert.Single(set.SearchDtcs("P0300"));

        var results = set.SearchDtcs(misfire.Description!.ToUpperInvariant());

        Assert.Contains(results, r => r.Code == "P0300");
    }

    [Fact]
    public void Manufacturer_specific_entries_and_blank_queries_return_nothing()
    {
        var set = Seed();

        Assert.Empty(set.SearchDtcs("B0001"));
        Assert.Empty(set.SearchDtcs("  "));
        Assert.Empty(set.SearchDtcs(null));
    }

    [Fact]
    public void Limit_is_applied_and_validated()
    {
        var set = Seed();

        Assert.Single(set.SearchDtcs("P0", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => set.SearchDtcs("P0", 0));
    }
}
