using Contracts;
using Diagnostic.Core;
using Diagnostic.Presentation.ViewModels;
using VehicleData;
using DtcDefinition = Diagnostic.Core.DtcDefinition;

namespace Diagnostic.Presentation.Tests;

/// <summary>
/// The DTC screen's rows: what the engine's description service returned, where it came from, and the states for
/// a code without a definition. The definition source here is a stub with invented text; the real wiring over the
/// shipped definition data is tested in Desktop.Tests.
/// </summary>
public sealed class DtcDescriptionRowsTests : IDisposable
{
    // Invented source (sample_unverified); not real data.
    private const string Data = """
        {
          "meta": { "format_version": 1, "data_version": 3, "generated_at": "2026-12-02T00:00:00Z" },
          "sources": [
            { "key": "test-sample", "name": "Invented test data", "license": "none (test only)", "retrieved_at": "2026-11-30", "verification": "sample_unverified", "notes": "not real" }
          ]
        }
        """;

    private readonly List<string> _dirs = new();

    public void Dispose()
    {
        foreach (var dir in _dirs)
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

    private VehicleDataService LoadedService(bool present)
    {
        var dir = Path.Combine(Path.GetTempPath(), "dtcrows-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        var path = Path.Combine(dir, "vehicle-definitions.json");
        if (present)
        {
            File.WriteAllText(path, Data);
        }

        var service = new VehicleDataService(path);
        service.Load();
        return service;
    }

    private sealed class StubSource : IDtcDefinitionSource
    {
        private readonly Dictionary<string, DtcDefinition> _definitions;

        public StubSource(params (string Code, string Description, string SourceId)[] definitions) =>
            _definitions = definitions.ToDictionary(d => d.Code, d => new DtcDefinition(d.Description, d.SourceId));

        public ValueTask<DtcDefinition?> FindGenericAsync(string code, CancellationToken ct) =>
            ValueTask.FromResult(_definitions.GetValueOrDefault(code));
    }

    private sealed class ThrowingSource : IDtcDefinitionSource
    {
        public ValueTask<DtcDefinition?> FindGenericAsync(string code, CancellationToken ct) =>
            throw new InvalidOperationException("boom");
    }

    private static async Task<DtcViewModel> ReadAsync(
        Harness h, IDtcDefinitionSource source, VehicleDataService? service)
    {
        await h.ConnectAndScanAsync();
        var described = new DtcDescribingDiagnosticService(h.Diagnostics, source);
        var vm = new DtcViewModel(described, h.Session, service);
        await vm.ReadCommand.ExecuteAsync();
        return vm;
    }

    [Fact]
    public async Task ADescribedCode_ShowsItsDescriptionAndDataSource_AndAnUnknownCodeShowsNoDefinition()
    {
        var h = new Harness();
        var vm = await ReadAsync(
            h, new StubSource(("P0300", "Test description for P0300", "test-sample")), LoadedService(present: true));

        Assert.Equal(3, vm.Rows.Count);
        Assert.Equal(vm.Dtcs.Count, vm.Rows.Count);

        var described = vm.Rows.Single(row => row.Code == "P0300");
        Assert.True(described.HasDescription);
        Assert.Equal("Test description for P0300", described.Description);
        Assert.Equal("Invented test data", described.SourceName);
        Assert.Equal("DefVerification_SampleUnverified", described.SourceKey);
        Assert.Null(described.MissingKey);

        var others = vm.Rows.Where(row => row.Code != "P0300").ToList();
        Assert.NotEmpty(others);
        Assert.All(others, row =>
        {
            Assert.True(row.LacksDescription);
            Assert.Null(row.Description);
            Assert.Equal("DtcNoDefinition", row.MissingKey);
            Assert.Null(row.SourceName);
        });
    }

    [Fact]
    public async Task TheEnginesRecords_KeepTheirDescriptionAndSourceId_AsTheRowsAreBuiltFromThem()
    {
        var h = new Harness();
        var vm = await ReadAsync(
            h, new StubSource(("P0300", "Test description for P0300", "test-sample")), LoadedService(present: true));

        var record = vm.Dtcs.Single(dtc => dtc.Code == "P0300");
        Assert.Equal("Test description for P0300", record.Description);
        Assert.Equal("test-sample", record.SourceId);
        Assert.True(record.IsConfirmed);
    }

    [Fact]
    public async Task WhenNoDefinitionDataIsLoaded_TheRowsSayDefinitionsAreUnavailable_NotThatTheCodeHasNone()
    {
        var h = new Harness();
        var vm = await ReadAsync(h, new StubSource(), LoadedService(present: false));

        Assert.Equal(3, vm.Rows.Count);
        Assert.All(vm.Rows, row =>
        {
            Assert.False(row.HasDescription);
            Assert.Equal("DtcDefUnavailable", row.MissingKey);
        });
    }

    [Fact]
    public async Task WithoutAVehicleDataService_TheRowsSayDefinitionsAreUnavailable()
    {
        var h = new Harness();
        var vm = await ReadAsync(h, new StubSource(), service: null);

        Assert.All(vm.Rows, row => Assert.Equal("DtcDefUnavailable", row.MissingKey));
    }

    [Fact]
    public async Task ADescriptionWhoseSourceTheDataDoesNotKnow_IsShownWithItsSourceIdAndAnUnknownVerification()
    {
        var h = new Harness();
        var vm = await ReadAsync(
            h, new StubSource(("P0300", "Some text", "no-such-source")), LoadedService(present: true));

        var row = vm.Rows.Single(r => r.Code == "P0300");
        Assert.Equal("no-such-source", row.SourceName);
        Assert.Equal("DefVerification_Unknown", row.SourceKey);
    }

    [Fact]
    public async Task AFailingDefinitionSource_NeverChangesTheCodesTheEngineReported()
    {
        var h = new Harness();
        var vm = await ReadAsync(h, new ThrowingSource(), LoadedService(present: true));

        Assert.Equal(3, vm.Dtcs.Count);
        Assert.Equal(3, vm.Rows.Count);
        Assert.All(vm.Rows, row =>
        {
            Assert.False(row.HasDescription);
            Assert.Equal("DtcNoDefinition", row.MissingKey);
        });
    }

    [Fact]
    public async Task Disconnecting_ClearsTheRowsAsWellAsTheCodes()
    {
        var h = new Harness();
        var vm = await ReadAsync(h, new StubSource(), LoadedService(present: true));
        Assert.NotEmpty(vm.Rows);

        h.Session.Clear();

        Assert.Empty(vm.Dtcs);
        Assert.Empty(vm.Rows);
    }
}
