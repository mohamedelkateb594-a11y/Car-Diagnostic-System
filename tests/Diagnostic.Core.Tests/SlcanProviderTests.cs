using Adapters.Vci;

namespace Diagnostic.Core.Tests;

public class SlcanProviderTests
{
    [Fact]
    public void Enumerates_distinct_serial_ports_as_unverified_hardware_sources()
    {
        var provider = new SlcanProvider(() => ["COM4", "COM3", "COM4"]);

        var sources = provider.Enumerate();

        Assert.Equal("SLCAN", provider.Name);
        Assert.Equal(new[] { "slcan:COM3", "slcan:COM4" }, sources.Select(source => source.Id));
        Assert.All(sources, source =>
        {
            Assert.False(source.IsSimulated);
            Assert.Contains("not verified on hardware", source.DisplayName, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Returns_no_sources_when_no_serial_ports_exist()
    {
        var provider = new SlcanProvider(() => []);

        Assert.Empty(provider.Enumerate());
    }
}
