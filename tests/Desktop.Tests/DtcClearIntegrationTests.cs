using System.IO;
using Contracts;
using Diagnostic.Core;
using Diagnostic.Desktop.Composition;
using Diagnostic.Desktop.Services;
using Diagnostic.Presentation;
using Diagnostic.Presentation.Services;
using Diagnostic.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using VehicleData;
using Xunit;

namespace Desktop.Tests;

/// <summary>Clearing codes through the real desktop registrations over the simulated backend (which cannot clear).</summary>
public class DtcClearIntegrationTests
{
    private sealed class AlwaysYes : IConfirmationService
    {
        public int Asked { get; private set; }

        public bool Confirm(string messageKey, string titleKey)
        {
            Asked++;
            return true;
        }
    }

    private static ServiceProvider BuildProvider(string dir)
    {
        var services = new ServiceCollection();
        services.AddDesktopServices(
            Path.Combine(dir, "user", "vehicle-definitions.json"), VehicleDataStartup.DefaultSeedPath());
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private static async Task ConnectAndScanAsync(ServiceProvider provider)
    {
        var connection = provider.GetRequiredService<ConnectionViewModel>();
        await connection.DiscoverCommand.ExecuteAsync();
        connection.SelectedDevice = connection.Devices[0];
        await connection.ConnectCommand.ExecuteAsync();
        Assert.True(provider.GetRequiredService<AppSession>().IsActive);
        await provider.GetRequiredService<ScanViewModel>().RunCommand.ExecuteAsync();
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
    public async Task TheRegistrations_GiveTheScreenAClearServiceThatCannotClear_AndTheWpfConfirmation()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dtc-clear-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await using var provider = BuildProvider(dir);

            Assert.IsType<CompatibilityGatedDtcClearService>(provider.GetRequiredService<IDtcClearService>());
            Assert.IsType<WpfConfirmationService>(provider.GetRequiredService<IConfirmationService>());

            // The singleton screen the app uses was given both services: its clear button is live once codes are listed.
            await ConnectAndScanAsync(provider);
            var screen = provider.GetRequiredService<DtcViewModel>();
            Assert.False(screen.ClearCommand.CanExecute(null));
            await screen.ReadCommand.ExecuteAsync();
            Assert.True(screen.ClearCommand.CanExecute(null));
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public async Task TheRegisteredClearer_KeepsItsAuditOnDisk()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dtc-clear-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await using var provider = BuildProvider(dir);

            await provider.GetRequiredService<DtcClearer>().ClearAsync(false, CancellationToken.None);

            var file = Assert.Single(Directory.GetFiles(dir, "service-audit.log", SearchOption.AllDirectories));
            Assert.Contains("ClearDtc", File.ReadAllText(file));
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public async Task WithAnImportedReferenceVehicle_TheRegisteredServicesRefuse()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dtc-clear-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await using var provider = BuildProvider(dir);
            await ConnectAndScanAsync(provider);
            var session = provider.GetRequiredService<AppSession>();
            // Invented TEST DATA: only the source prefix marks a record as imported.
            session.SetReferenceVehicle(new VehicleVariantInfo(
                "v:1", "TestMake", "Imported", 2015, 2016, null, null, 1.0, MatchBasis.MakeModelYear,
                "user-import:test:u", VerificationLevel.SampleUnverified));

            var diagnostics = provider.GetRequiredService<IDiagnosticService>();
            var read = await diagnostics.ReadDtcsAsync(
                session.Info!.SessionId, session.SelectedEcuId!, CancellationToken.None);
            var clear = await provider.GetRequiredService<IDtcClearService>().ClearAsync(true, CancellationToken.None);
            var list = await provider.GetRequiredService<ILiveParameterSource>().GetSupportedAsync(
                session.Info.SessionId, session.SelectedEcuId!, CancellationToken.None);

            Assert.Equal(CompatibilityGatedDiagnosticService.ErrorCode, read.ErrorCode);
            Assert.Equal(CompatibilityGatedDiagnosticService.ErrorCode, clear.ErrorCode);
            Assert.Equal(CompatibilityGatedDiagnosticService.ErrorCode, list.ErrorCode);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public async Task OnTheSimulatedBackend_ClearingIsRefused_NothingIsClaimed_AndTheCodesStay()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dtc-clear-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await using var provider = BuildProvider(dir);
            await ConnectAndScanAsync(provider);
            var yes = new AlwaysYes();
            var screen = new DtcViewModel(
                provider.GetRequiredService<IDiagnosticService>(),
                provider.GetRequiredService<AppSession>(),
                provider.GetRequiredService<VehicleDataService>(),
                null,
                provider.GetRequiredService<IDtcClearService>(),
                yes);
            await screen.ReadCommand.ExecuteAsync();
            var codes = screen.Rows.Select(row => row.Code).ToList();
            Assert.NotEmpty(codes);

            await screen.ClearCommand.ExecuteAsync();

            Assert.Equal(1, yes.Asked);
            Assert.Equal("DtcClearUnsupported", screen.StatusKey);
            Assert.Equal(codes, screen.Rows.Select(row => row.Code).ToList());
            Assert.True(provider.GetRequiredService<AppSession>().IsActive);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

}
