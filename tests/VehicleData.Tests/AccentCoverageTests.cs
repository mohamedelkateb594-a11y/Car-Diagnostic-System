using VehicleData;

namespace VehicleData.Tests;

public sealed class AccentCoverageTests
{
    [Fact]
    public async Task Accent_engines_are_searchable_and_only_the_1600_carries_a_market()
    {
        var repo = JsonVehicleDefinitionRepository.Load(
            RepoFiles.Find("data", "vehicle-definitions", "sources", "seed_data.json"));

        var found = await repo.SearchAsync("Hyundai", "Accent", 2013, null, CancellationToken.None);

        Assert.Equal(["G4FA", "G4FC", "G4LC"], found.Select(v => v.Engine!).Order(StringComparer.Ordinal));
        Assert.Equal("AU", found.Single(v => v.Engine == "G4FC").Market);
        Assert.All(found.Where(v => v.Engine != "G4FC"), v => Assert.Null(v.Market));
    }
}
