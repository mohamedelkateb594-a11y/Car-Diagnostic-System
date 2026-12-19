using System.IO;
using System.Xml.Linq;
using Diagnostic.Desktop.Composition;
using Diagnostic.Presentation;
using Diagnostic.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using VehicleData;
using Xunit;

namespace Desktop.Tests;

/// <summary>The data-origin lines: what the session and the data layer really report, on the real registrations.</summary>
public class DataOriginIntegrationTests
{
    private static readonly string[] OriginKeys =
    {
        "OriginSession_None",
        "OriginSession_Simulated",
        "OriginSession_Live",
        "OriginDefs_Unavailable",
        "OriginDefs_Sample",
        "OriginDefs_Loaded",
    };

    private static ServiceProvider BuildProvider(string dir)
    {
        var services = new ServiceCollection();
        services.AddDesktopServices(
            Path.Combine(dir, "user", "vehicle-definitions.json"), VehicleDataStartup.DefaultSeedPath());
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private static void DeleteQuietly(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task TheSessionLine_FollowsTheSession_AndNeverCallsASimulatedSessionLive()
    {
        var dir = Path.Combine(Path.GetTempPath(), "origin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await using var provider = BuildProvider(dir);
            var bar = provider.GetRequiredService<ReferenceVehicleViewModel>();
            var session = provider.GetRequiredService<AppSession>();
            var changed = new List<string?>();
            bar.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            Assert.Equal("OriginSession_None", bar.SessionOriginKey);

            var connection = provider.GetRequiredService<ConnectionViewModel>();
            await connection.DiscoverCommand.ExecuteAsync();
            connection.SelectedDevice = connection.Devices[0];
            await connection.ConnectCommand.ExecuteAsync();

            // The default backend is the simulator, so the line must say so.
            Assert.True(session.IsActive);
            Assert.True(session.IsSimulated);
            Assert.Equal("OriginSession_Simulated", bar.SessionOriginKey);
            Assert.Contains(nameof(ReferenceVehicleViewModel.SessionOriginKey), changed);

            session.Clear();
            Assert.Equal("OriginSession_None", bar.SessionOriginKey);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public async Task TheDefinitionsLine_ReportsWhetherTheFileIsLoaded_AndWhetherItContainsSampleData()
    {
        var dir = Path.Combine(Path.GetTempPath(), "origin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await using var provider = BuildProvider(dir);
            var bar = provider.GetRequiredService<ReferenceVehicleViewModel>();
            var data = provider.GetRequiredService<VehicleDataService>();

            var expected = data.Reader is null
                ? "OriginDefs_Unavailable"
                : data.Definitions?.ContainsSampleData == true ? "OriginDefs_Sample" : "OriginDefs_Loaded";

            Assert.Equal(expected, bar.DefinitionsOriginKey);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public void EveryOriginKey_HasAnEnglishAndAnArabicText()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "CarDiagnosticSystem.sln")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        Dictionary<string, string> Texts(string name) => XDocument
            .Load(Path.Combine(root.FullName, "src", "Diagnostic.Desktop", "Resources", "Strings", name))
            .Root!.Elements()
            .Where(element => element.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml")) is not null)
            .ToDictionary(
                element => (string)element.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))!,
                element => element.Value);

        var english = Texts("Reference.en.xaml");
        var arabic = Texts("Reference.ar.xaml");
        foreach (var key in OriginKeys)
        {
            Assert.False(string.IsNullOrWhiteSpace(english.GetValueOrDefault(key)), $"{key} (en)");
            Assert.False(string.IsNullOrWhiteSpace(arabic.GetValueOrDefault(key)), $"{key} (ar)");
        }

        // The simulated line must say SIMULATED, in both languages' wording: it is the one that prevents a false claim.
        Assert.Contains("SIMULATED", english["OriginSession_Simulated"]);
        Assert.Contains("SAMPLE", english["OriginDefs_Sample"]);
    }
}
