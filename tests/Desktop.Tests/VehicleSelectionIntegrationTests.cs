using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Contracts;
using Diagnostic.Desktop.Composition;
using Diagnostic.Desktop.Navigation;
using Diagnostic.Desktop.ViewModels;
using Diagnostic.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using VehicleData;
using Xunit;

namespace Desktop.Tests;

/// <summary>
/// The vehicle selection screen wired into the desktop app: composition, the two shipped data files and the strings.
/// </summary>
public class VehicleSelectionIntegrationTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CarDiagnosticSystem.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir.FullName;
    }

    private static string NewTempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "desktop-selection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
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

    // The real shipped seed and the real shipped data files; the per-user definition file lives in a temp folder.
    private static ServiceProvider BuildProvider(string dir, string? vinSourcesPath = null, string? rootKeysPath = null)
    {
        var services = new ServiceCollection();
        services.AddDesktopServices(
            Path.Combine(dir, "user", "vehicle-definitions.json"),
            VehicleDataStartup.DefaultSeedPath(),
            vinSourcesPath,
            rootKeysPath);
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }

    // ---- composition ----

    [Fact]
    public async Task TheVehicleSelectionScreen_IsARealScreen_SharingTheOneVehicleDataService()
    {
        var dir = NewTempDirectory();
        try
        {
            await using var provider = BuildProvider(dir);
            _ = provider.GetRequiredService<MainViewModel>();
            var navigation = provider.GetRequiredService<INavigationService>();

            Assert.True(navigation.NavigateTo("vehicleselect"));

            var vm = Assert.IsType<VehicleSelectionViewModel>(navigation.Current);
            Assert.Same(vm, provider.GetRequiredService<VehicleSelectionViewModel>());
            await vm.SettledAsync();
            Assert.True(vm.HasData);
            Assert.Contains("Toyota", vm.Makes);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public async Task TheScreenAnswersVinAndTroubleCodeQueries_FromTheShippedFiles()
    {
        var dir = NewTempDirectory();
        try
        {
            await using var provider = BuildProvider(dir);
            var vm = provider.GetRequiredService<VehicleSelectionViewModel>();
            await vm.SettledAsync();

            vm.VinText = "1M8GDM9AXKP042788";
            await vm.DecodeVinCommand.ExecuteAsync();
            vm.DtcQuery = "P0300";

            Assert.Equal("VinSel_Valid", vm.VinStateKey);
            Assert.Contains(vm.DtcResults, row => row.Code == "P0300");
            Assert.True(vm.VinTable.IsLoaded);
            Assert.Null(vm.Trust.ErrorCode);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public async Task MissingDataFiles_AreReportedWithTheirCodes_AndTheScreenStillWorks()
    {
        var dir = NewTempDirectory();
        try
        {
            await using var provider = BuildProvider(
                dir, Path.Combine(dir, "no-vin.json"), Path.Combine(dir, "no-keys.json"));
            var vm = provider.GetRequiredService<VehicleSelectionViewModel>();
            await vm.SettledAsync();

            Assert.Equal("WMI_NOT_FOUND", vm.VinTable.ErrorCode);
            Assert.Equal("SelVinTable_NotLoaded", vm.VinTableStateKey);
            Assert.Equal("TRUST_NOT_FOUND", vm.Trust.ErrorCode);
            Assert.Equal("SelTrust_Error", vm.TrustStateKey);
            Assert.False(vm.Trust.HasKeys);

            vm.VinText = "1M8GDM9AXKP042788";
            await vm.DecodeVinCommand.ExecuteAsync();
            Assert.Equal("VinSel_Valid", vm.VinStateKey);
            Assert.Equal("VinSel_MfrNoTable", vm.VinManufacturerKey);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    // ---- shipping ----

    [Fact]
    public void TheVinSourceFile_IsNextToTheApplication_AndLoads()
    {
        var path = VehicleSelectionStartup.DefaultVinSourcesPath();

        Assert.True(File.Exists(path), VehicleSelectionStartup.VinSourcesFileName + " was not copied next to the application.");
        var registry = WmiRegistry.LoadFile(path);
        Assert.NotEmpty(registry.Sources);
        Assert.All(registry.Sources, source => Assert.False(string.IsNullOrWhiteSpace(source.License)));
    }

    [Fact]
    public void TheRootKeyFile_IsNextToTheApplication_HoldsPublicKeysOnly_AndLoads()
    {
        var path = VehicleSelectionStartup.DefaultRootKeysPath();

        Assert.True(File.Exists(path), VehicleSelectionStartup.RootKeysFileName + " was not copied next to the application.");
        Assert.DoesNotContain("PRIVATE KEY", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);
        var keys = TrustedRootKeys.LoadFile(path);
        Assert.All(keys.Keys, key => Assert.Equal(32, key.PublicKey.Length));
    }

    [Fact]
    public void NoPrivateKeyFile_IsShippedWithTheApplication()
    {
        var shipped = Directory.EnumerateFiles(AppContext.BaseDirectory, "*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".pem", StringComparison.OrdinalIgnoreCase)
                           || file.EndsWith(".key", StringComparison.OrdinalIgnoreCase)
                           || file.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase)
                           || file.EndsWith(".p12", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Empty(shipped);
    }

    // ---- strings ----

    private static HashSet<string> StringKeys(string fileName)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var path = Path.Combine(RepoRoot(), "src", "Diagnostic.Desktop", "Resources", "Strings", fileName);
        var root = XDocument.Load(path).Root;
        Assert.NotNull(root);
        return root.Elements()
            .Select(element => (string?)element.Attribute(x + "Key"))
            .OfType<string>()
            .ToHashSet();
    }

    [Fact]
    public void EnglishAndArabicStrings_HaveTheSameKeys()
    {
        var english = StringKeys("Strings.en.xaml");
        var arabic = StringKeys("Strings.ar.xaml");

        Assert.Empty(english.Except(arabic));
        Assert.Empty(arabic.Except(english));
    }

    [Fact]
    public void EveryStringTheSelectionScreenUses_Exists()
    {
        var english = StringKeys("Strings.en.xaml");
        var viewXaml = File.ReadAllText(Path.Combine(
            RepoRoot(), "src", "Diagnostic.Desktop", "Views", "VehicleSelectionView.xaml"));

        var used = Regex.Matches(viewXaml, @"\[([A-Za-z0-9_]+)\]").Select(match => match.Groups[1].Value)
            .Concat(VehicleSelectionViewModel.LocalizationKeys)
            .Concat(Enum.GetValues<VerificationLevel>().Select(level => "DefVerification_" + level))
            .Concat(new[] { "NavVehicleSelect", "OpStatus_Cancelled" })
            .Distinct()
            .ToList();

        Assert.NotEmpty(used);
        Assert.Empty(used.Where(key => !english.Contains(key)));
    }
}
