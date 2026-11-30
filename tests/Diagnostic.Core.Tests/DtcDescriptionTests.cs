using System.Text;
using Adapters.Mock;
using Contracts;

namespace Diagnostic.Core.Tests;

public class DtcDescriptionTests
{
    // TEST DATA ONLY: invented text that must never be shown as a real definition.
    private const string TestData = """
        {
          "sources": [
            { "key": "test-confirmed", "license": "test only", "verification": "cross_checked" },
            { "key": "test-unconfirmed", "license": "test only", "verification": "standard" }
          ],
          "dtcs": [
            { "code": "P0100", "description": "TEST description A", "source": "test-confirmed" },
            { "code": "P0171", "description": "TEST description B", "source": "test-unconfirmed" },
            { "code": "P0300", "description": "TEST description C", "source": "test-confirmed", "is_generic": false }
          ]
        }
        """;

    private const string Sedan = "mock-sedan";
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task Only_confirmed_generic_definitions_are_returned()
    {
        var source = Load(TestData);

        Assert.Equal(
            new DtcDefinition("TEST description A", "test-confirmed"),
            await source.FindGenericAsync("p0100", None));
        Assert.Null(await source.FindGenericAsync("P0171", None));
        Assert.Null(await source.FindGenericAsync("P0300", None));
        Assert.Null(await source.FindGenericAsync("P0999", None));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"sources":[],"dtcs":[{"code":"P0100","description":"x","source":"missing"}]}""")]
    [InlineData("""{"sources":[{"key":"a","verification":"verified"}],"dtcs":[]}""")]
    [InlineData("""{"sources":[{"key":"a","license":"t","verification":"verified"}],"dtcs":[{"code":"P0100","description":" ","source":"a"}]}""")]
    [InlineData("""{"sources":[{"key":"a","license":"t","verification":"verified"}],"dtcs":[{"code":"P0100","description":"x","source":"a"},{"code":"P0100","description":"y","source":"a"}]}""")]
    public void Invalid_data_is_rejected(string json) =>
        Assert.Throws<InvalidDataException>(() => Load(json));

    [Fact]
    public async Task Read_and_scan_results_carry_the_description_and_its_source()
    {
        await using var mock = new MockDiagnosticService();
        var service = new DtcDescribingDiagnosticService(mock, Load(TestData));
        var sessionId = await StartAsync(service);

        var read = await service.ReadDtcsAsync(sessionId, "obd2", None);
        Assert.Equal(OperationStatus.Success, read.Status);
        Assert.True(read.IsSimulated);
        AssertDescribed(read.Data);

        var scan = await service.FullScanAsync(sessionId, None);
        Assert.NotNull(scan.Data);
        AssertDescribed(Assert.Single(scan.Data).Dtcs);
    }

    [Fact]
    public async Task A_failing_source_keeps_the_codes_and_the_status()
    {
        await using var mock = new MockDiagnosticService();
        var service = new DtcDescribingDiagnosticService(mock, new FailingDefinitions());
        var sessionId = await StartAsync(service);

        var read = await service.ReadDtcsAsync(sessionId, "obd2", None);

        Assert.Equal(OperationStatus.Success, read.Status);
        Assert.NotNull(read.Data);
        Assert.NotEmpty(read.Data);
        Assert.All(read.Data, record => Assert.Null(record.Description));
        Assert.Contains("descriptions are unavailable", read.Message);
    }

    [Fact]
    public async Task Cancelling_during_the_lookup_is_reported_as_cancelled()
    {
        using var cts = new CancellationTokenSource();
        await using var mock = new MockDiagnosticService();
        var service = new DtcDescribingDiagnosticService(mock, new CancellingDefinitions(cts));
        var sessionId = await StartAsync(service);

        var read = await service.ReadDtcsAsync(sessionId, "obd2", cts.Token);

        Assert.Equal(OperationStatus.Cancelled, read.Status);
        Assert.Null(read.Data);
    }

    [Fact]
    public async Task A_failed_read_is_passed_through_unchanged()
    {
        await using var mock = new MockDiagnosticService();
        var service = new DtcDescribingDiagnosticService(mock, new FailingDefinitions());

        var read = await service.ReadDtcsAsync(Guid.NewGuid(), "obd2", None);

        Assert.Equal(OperationStatus.Failed, read.Status);
        Assert.Equal("UnknownSession", read.ErrorCode);
        Assert.DoesNotContain("descriptions", read.Message);
    }

    private static JsonDtcDefinitionSource Load(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return JsonDtcDefinitionSource.Load(stream);
    }

    private static async Task<Guid> StartAsync(IDiagnosticService service)
    {
        var started = await service.StartSessionAsync(Sedan, null, None);
        Assert.NotNull(started.Data);
        return started.Data.SessionId;
    }

    private static void AssertDescribed(IReadOnlyList<DtcRecord>? records)
    {
        Assert.NotNull(records);
        Assert.Equal(new[] { "P0100", "P0171", "P0300" }, records.Select(r => r.Code).Order());
        var known = Assert.Single(records, r => r.Code == "P0100");
        Assert.Equal("TEST description A", known.Description);
        Assert.Equal("test-confirmed", known.SourceId);
        Assert.All(records.Where(r => r.Code != "P0100"), r => Assert.Null(r.Description));
    }

    private sealed class FailingDefinitions : IDtcDefinitionSource
    {
        public ValueTask<DtcDefinition?> FindGenericAsync(string code, CancellationToken ct) =>
            throw new IOException("TEST failure");
    }

    private sealed class CancellingDefinitions(CancellationTokenSource cts) : IDtcDefinitionSource
    {
        public ValueTask<DtcDefinition?> FindGenericAsync(string code, CancellationToken ct)
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<DtcDefinition?>(null);
        }
    }
}
