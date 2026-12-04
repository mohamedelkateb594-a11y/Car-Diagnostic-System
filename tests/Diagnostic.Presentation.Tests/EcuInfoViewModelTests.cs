using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

/// <summary>
/// ECU information screen against a fake source, so these tests isolate the screen from the engine.
/// The ECU list comes from a real scan over the simulated engine (Harness).
/// </summary>
public class EcuInfoViewModelTests
{
    private static OperationResult<IReadOnlyList<EcuInfoRow>> Result(
        OperationStatus status,
        IReadOnlyList<EcuInfoRow>? rows,
        bool simulated = true,
        string? message = null)
        => new(status, rows, message, null, DateTimeOffset.UtcNow, simulated);

    private static EcuInfoRow Row(string field, OperationStatus status, string? value = null, string? raw = null)
        => new(field, status, value, raw, "test.id", null);

    private static async Task<(Harness Harness, FakeSource Source, EcuInfoViewModel Vm)> CreateAsync()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var source = new FakeSource();
        return (h, source, new EcuInfoViewModel(source, h.Session));
    }

    [Fact]
    public async Task ShowsEveryRowTheSourceReturned_WithTheSimulationFlag()
    {
        var (_, source, vm) = await CreateAsync();
        source.Next = Result(OperationStatus.Success, new[]
        {
            Row("PartNumber", OperationStatus.Success, "TEST-PN"),
            Row("EcuName", OperationStatus.Success, "TEST-ECU"),
        });

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal(2, vm.Rows.Count);
        Assert.True(vm.IsSimulated);
        Assert.Equal("OpStatus_Success", vm.StatusKey);
        Assert.Equal("TEST-PN", vm.Rows[0].DisplayValue);
        Assert.Equal("EcuInfoField_PartNumber", vm.Rows[0].FieldKey);
        Assert.Equal("EcuInfoRow_Ok", vm.Rows[0].StateKey);
    }

    [Fact]
    public async Task APartialResult_IsNotShownAsComplete_AndAMissingValueIsADash()
    {
        var (_, source, vm) = await CreateAsync();
        source.Next = Result(OperationStatus.PartialSuccess, new[]
        {
            Row("CalibrationId", OperationStatus.Success, "TEST-CAL"),
            Row("Supplier", OperationStatus.Unsupported),
        });

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal("OpStatus_PartialSuccess", vm.StatusKey);
        var supplier = Assert.Single(vm.Rows, row => row.Field == "Supplier");
        Assert.Null(supplier.Value);
        Assert.Equal("\u2014", supplier.DisplayValue);
        Assert.Equal("EcuInfoRow_Unsupported", supplier.StateKey);
    }

    [Fact]
    public async Task DataThatIsNotText_IsShownAsRawBytes_NotAsAValue()
    {
        var (_, source, vm) = await CreateAsync();
        source.Next = Result(OperationStatus.PartialSuccess, new[]
        {
            Row("SoftwareVersion", OperationStatus.PartialSuccess, null, "01 02"),
        });

        await vm.ReadCommand.ExecuteAsync();

        var row = Assert.Single(vm.Rows);
        Assert.Null(row.Value);
        Assert.Equal("01 02", row.DisplayValue);
        Assert.Equal("EcuInfoRow_Raw", row.StateKey);
    }

    [Fact]
    public async Task SeveralRowsForTheSameField_AreAllShown()
    {
        var (_, source, vm) = await CreateAsync();
        source.Next = Result(OperationStatus.Success, new[]
        {
            Row("CalibrationId", OperationStatus.Success, "A"),
            Row("CalibrationId", OperationStatus.Success, "B"),
        });

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal(new[] { "A", "B" }, vm.Rows.Select(row => row.Value).ToArray());
    }

    [Fact]
    public async Task WhenTheEngineReturnsNoData_NoRowsAreShown_AndTheStatusIsTheEngines()
    {
        var (_, source, vm) = await CreateAsync();
        source.Next = Result(OperationStatus.Cancelled, null);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Empty(vm.Rows);
        Assert.False(vm.IsSimulated);
        Assert.Equal("OpStatus_Cancelled", vm.StatusKey);
    }

    [Fact]
    public async Task ALostConnection_EndsTheSession()
    {
        var (h, source, vm) = await CreateAsync();
        source.Next = Result(OperationStatus.NotConnected, null);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal("OpStatus_NotConnected", vm.StatusKey);
        Assert.False(h.Session.IsActive);
    }

    [Fact]
    public async Task AFailingSource_IsReportedAsFailed_NotAsSuccess()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new EcuInfoViewModel(new ThrowingSource(), h.Session);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Empty(vm.Rows);
        Assert.Equal("OpStatus_Failed", vm.StatusKey);
    }

    [Fact]
    public async Task TheUnavailableSource_SaysItIsNotConnected_AndInventsNothing()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new EcuInfoViewModel(new UnavailableEcuInfoSource(), h.Session);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Empty(vm.Rows);
        Assert.Equal("OpStatus_Unsupported", vm.StatusKey);
        Assert.False(string.IsNullOrEmpty(vm.StatusDetail));
    }

    [Fact]
    public void Read_IsDisabled_WithoutASession()
    {
        var h = new Harness();
        var vm = new EcuInfoViewModel(new FakeSource(), h.Session);

        Assert.False(vm.ReadCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(OperationStatus.Success, "EcuInfoRow_Ok")]
    [InlineData(OperationStatus.PartialSuccess, "EcuInfoRow_Raw")]
    [InlineData(OperationStatus.Unsupported, "EcuInfoRow_Unsupported")]
    [InlineData(OperationStatus.NotApplicable, "EcuInfoRow_NotApplicable")]
    [InlineData(OperationStatus.Timeout, "EcuInfoRow_Unreadable")]
    [InlineData(OperationStatus.TransportError, "EcuInfoRow_Unreadable")]
    [InlineData(OperationStatus.InvalidResponse, "EcuInfoRow_Failed")]
    [InlineData(OperationStatus.Failed, "EcuInfoRow_Failed")]
    public void EveryRowStatus_MapsToItsOwnLabel(OperationStatus status, string expectedKey)
    {
        Assert.Equal(expectedKey, Row("Supplier", status).StateKey);
    }

    private sealed class FakeSource : IEcuInfoSource
    {
        public OperationResult<IReadOnlyList<EcuInfoRow>> Next { get; set; } =
            Result(OperationStatus.Unsupported, null);

        public Task<OperationResult<IReadOnlyList<EcuInfoRow>>> ReadAsync(
            Guid sessionId, string ecuId, CancellationToken ct) => Task.FromResult(Next);
    }

    private sealed class ThrowingSource : IEcuInfoSource
    {
        public Task<OperationResult<IReadOnlyList<EcuInfoRow>>> ReadAsync(
            Guid sessionId, string ecuId, CancellationToken ct) => throw new InvalidOperationException("boom");
    }
}
