using System.IO;
using System.Xml.Linq;
using Diagnostic.Desktop.Composition;
using Diagnostic.Presentation;
using Diagnostic.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Desktop.Tests;

/// <summary>Vehicle Selection to ECU Info through the real desktop registrations and the shipped seed data.</summary>
public class ReferenceVehicleIntegrationTests
{
    private static ServiceProvider BuildProvider(string dir)
    {
        var services = new ServiceCollection();
        services.AddDesktopServices(
            Path.Combine(dir, "user", "vehicle-definitions.json"), VehicleDataStartup.DefaultSeedPath());
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    [Fact]
    public async Task TheChosenVehicle_RefreshesEcuInfoByItself_IsLabelledManual_AndCanBeRemoved()
    {
        var dir = Path.Combine(Path.GetTempPath(), "reference-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await using var provider = BuildProvider(dir);
            var picker = provider.GetRequiredService<VehicleSelectionViewModel>();
            var reference = provider.GetRequiredService<ReferenceVehicleViewModel>();
            var ecuInfo = provider.GetRequiredService<EcuInfoViewModel>();
            var session = provider.GetRequiredService<AppSession>();
            await picker.SettledAsync();
            Assert.False(reference.LoadCommand.CanExecute(null));

            picker.SelectedMake = "Toyota";
            await picker.SettledAsync();
            await reference.LoadCommand.ExecuteAsync();
            Assert.NotEmpty(reference.Candidates);
            Assert.Null(session.ReferenceVehicle); // nothing is chosen automatically
            Assert.Equal(DefinitionState.NotLookedUp, ecuInfo.DefinitionLookup);

            reference.SelectedCandidate = reference.Candidates[0];
            await reference.UseCommand.ExecuteAsync();

            // No lookup button was pressed: the screen follows the choice by itself.
            await ecuInfo.PendingRefresh;
            Assert.Equal(DefinitionState.Matched, ecuInfo.DefinitionLookup);
            Assert.Equal("DefState_MatchedManual", ecuInfo.DefinitionStatusKey);
            Assert.Equal(reference.ActiveText, ecuInfo.VariantText);
            Assert.Null(session.Vehicle); // the car's identity is never filled from the choice

            await reference.ClearCommand.ExecuteAsync();
            await ecuInfo.PendingRefresh;
            Assert.Equal(DefinitionState.NoVehicle, ecuInfo.DefinitionLookup);
            Assert.Empty(ecuInfo.EcuDefinitions);
            Assert.False(reference.HasActive);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void EnglishAndArabicReferenceStrings_HaveTheSameKeys()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "CarDiagnosticSystem.sln")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        HashSet<string> Keys(string name) => XDocument
            .Load(Path.Combine(root.FullName, "src", "Diagnostic.Desktop", "Resources", "Strings", name))
            .Root!.Elements()
            .Select(element => (string?)element.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml")))
            .OfType<string>()
            .ToHashSet();

        var english = Keys("Reference.en.xaml");
        Assert.True(english.SetEquals(Keys("Reference.ar.xaml")));
        Assert.Contains("EcuInfoNoSession", english);
        Assert.Contains("EcuInfoNotRead", english);
    }
}
