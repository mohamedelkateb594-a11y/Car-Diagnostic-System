using System.IO;
using System.Xml.Linq;
using Diagnostic.Desktop.Composition;
using Diagnostic.Presentation;
using Diagnostic.Presentation.Services;
using Diagnostic.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using VehicleData;
using Xunit;
using VerificationLevel = Diagnostic.Presentation.Services.VerificationLevel;

namespace Desktop.Tests;

/// <summary>
/// The verification status shown above every screen: unverified, simulated, verified on hardware, and the rules that
/// keep a verified state from being claimed without a source or on a simulated session.
/// </summary>
public class HardwareVerificationIntegrationTests
{
    private sealed class FakeVerification : IDataVerificationSource
    {
        public DataVerification? Current { get; set; }

        public event EventHandler? Changed;

        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
    }

    private static ServiceProvider BuildProvider(string dir, FakeVerification? fake = null)
    {
        var services = new ServiceCollection();
        services.AddDesktopServices(
            Path.Combine(dir, "user", "vehicle-definitions.json"), VehicleDataStartup.DefaultSeedPath());
        if (fake is not null)
        {
            services.AddSingleton<IDataVerificationSource>(fake);
        }

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    // The default backend is the simulator; a real device is a session with the simulated flag off.
    private static async Task ConnectAsync(ServiceProvider provider, bool realDevice)
    {
        var connection = provider.GetRequiredService<ConnectionViewModel>();
        await connection.DiscoverCommand.ExecuteAsync();
        connection.SelectedDevice = connection.Devices[0];
        await connection.ConnectCommand.ExecuteAsync();
        var session = provider.GetRequiredService<AppSession>();
        Assert.True(session.IsActive);
        if (realDevice)
        {
            session.SetSession(session.Info! with { IsSimulated = false });
        }
    }

    private static async Task WithDirAsync(Func<string, Task> body)
    {
        var dir = Path.Combine(Path.GetTempPath(), "verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await body(dir);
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
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public Task NoSession_ShowsNoVerificationAtAll() => WithDirAsync(async dir =>
    {
        await using var provider = BuildProvider(dir);
        var bar = provider.GetRequiredService<ReferenceVehicleViewModel>();

        Assert.Null(bar.Verification);
        Assert.Equal("Verification_None", bar.VerificationLevelKey);
        Assert.False(bar.HasVerificationSourceLine);
    });

    [Fact]
    public Task Simulated_IsSaidSimulated_AndNothingCanMakeItVerified() => WithDirAsync(async dir =>
    {
        var claimsVerified = new FakeVerification
        {
            Current = new DataVerification(VerificationLevel.VerifiedOnHardware, "Bench report", "claims everything is fine"),
        };
        await using var provider = BuildProvider(dir, claimsVerified);
        var bar = provider.GetRequiredService<ReferenceVehicleViewModel>();

        await ConnectAsync(provider, realDevice: false);

        Assert.Equal(VerificationLevel.Simulated, bar.Verification!.Level);
        Assert.Equal("Verification_Simulated", bar.VerificationLevelKey);
        Assert.False(bar.HasVerificationSourceLine);
        Assert.False(bar.HasVerificationSourceName);
        Assert.False(bar.HasVerificationDetail);
    });

    [Fact]
    public Task ARealDevice_WithTheDefaultSource_IsUnverified_WithNoSourceRecorded() => WithDirAsync(async dir =>
    {
        await using var provider = BuildProvider(dir);
        var bar = provider.GetRequiredService<ReferenceVehicleViewModel>();

        await ConnectAsync(provider, realDevice: true);

        Assert.Equal(VerificationLevel.Unverified, bar.Verification!.Level);
        Assert.Equal("Verification_Unverified", bar.VerificationLevelKey);
        Assert.True(bar.HasVerificationSourceLine);
        Assert.Equal("VerificationSource_None", bar.VerificationSourceKey);
        Assert.False(bar.HasVerificationSourceName);
    });

    [Fact]
    public Task VerifiedOnHardware_ShowsTheSource_AndTheDetailAsWritten() => WithDirAsync(async dir =>
    {
        var fake = new FakeVerification
        {
            Current = new DataVerification(
                VerificationLevel.VerifiedOnHardware, "Bench test 2026-12-01", "Checked on one vehicle only"),
        };
        await using var provider = BuildProvider(dir, fake);
        var bar = provider.GetRequiredService<ReferenceVehicleViewModel>();

        await ConnectAsync(provider, realDevice: true);

        Assert.Equal(VerificationLevel.VerifiedOnHardware, bar.Verification!.Level);
        Assert.Equal("Verification_Verified", bar.VerificationLevelKey);
        Assert.True(bar.HasVerificationSourceLine);
        Assert.Equal("VerificationSource_Named", bar.VerificationSourceKey);
        Assert.Equal("Bench test 2026-12-01", bar.VerificationSourceName);
        Assert.Equal("Checked on one vehicle only", bar.VerificationDetail);
    });

    [Fact]
    public Task AVerifiedClaimWithoutASource_IsShownUnverified() => WithDirAsync(async dir =>
    {
        var fake = new FakeVerification { Current = new DataVerification(VerificationLevel.VerifiedOnHardware, "  ") };
        await using var provider = BuildProvider(dir, fake);
        var bar = provider.GetRequiredService<ReferenceVehicleViewModel>();

        await ConnectAsync(provider, realDevice: true);

        Assert.Equal(VerificationLevel.Unverified, bar.Verification!.Level);
        Assert.Equal("VerificationSource_None", bar.VerificationSourceKey);
        Assert.Null(bar.VerificationSourceName);
    });

    [Fact]
    public Task WhenTheSourceChanges_TheScreenFollows() => WithDirAsync(async dir =>
    {
        var fake = new FakeVerification { Current = new DataVerification(VerificationLevel.Unverified) };
        await using var provider = BuildProvider(dir, fake);
        var bar = provider.GetRequiredService<ReferenceVehicleViewModel>();
        await ConnectAsync(provider, realDevice: true);
        Assert.Equal("Verification_Unverified", bar.VerificationLevelKey);
        var changed = new List<string?>();
        bar.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        fake.Current = new DataVerification(VerificationLevel.VerifiedOnHardware, "Bench test");
        fake.Raise();

        Assert.Contains(nameof(ReferenceVehicleViewModel.VerificationLevelKey), changed);
        Assert.Equal("Verification_Verified", bar.VerificationLevelKey);

        // Ending the session removes the verification line with it.
        provider.GetRequiredService<AppSession>().Clear();
        Assert.Equal("Verification_None", bar.VerificationLevelKey);
    });

    [Fact]
    public void EveryVerificationKey_HasAnEnglishAndAnArabicText()
    {
        var keys = new[]
        {
            "Verification_None",
            "Verification_Simulated",
            "Verification_Unverified",
            "Verification_Verified",
            "VerificationSource_None",
            "VerificationSource_Named",
        };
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
        foreach (var key in keys)
        {
            Assert.False(string.IsNullOrWhiteSpace(english.GetValueOrDefault(key)), $"{key} (en)");
            Assert.False(string.IsNullOrWhiteSpace(arabic.GetValueOrDefault(key)), $"{key} (ar)");
        }

        Assert.Contains("NOT verified", english["Verification_Unverified"]);
        Assert.Contains("SIMULATED", english["Verification_Simulated"]);
    }
}
