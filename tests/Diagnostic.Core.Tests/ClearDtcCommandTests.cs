using Adapters.Mock;
using Contracts;
using Diagnostic.Cli;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: the console clear-dtc and audit-report commands. No real clear is performed.</summary>
public sealed class ClearDtcCommandTests : IDisposable
{
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"clear-{Guid.NewGuid():N}");

    private string AuditFile => Path.Combine(_folder, "audit.jsonl");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task Without_confirm_the_refusal_is_recorded_and_reported()
    {
        var (code, _) = await RunAsync("clear-dtc", "--simulate", "--audit", AuditFile);
        var (reportCode, report) = await RunAsync("audit-report", AuditFile);

        Assert.Equal(1, code);
        Assert.Equal(0, reportCode);
        Assert.Contains("refused, clear not sent", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_simulated_vehicle_rejects_the_clear_and_both_steps_are_recorded()
    {
        var (code, text) = await RunAsync("clear-dtc", "--simulate", "--audit", AuditFile, "--confirm");
        var content = new FileServiceAuditLog(AuditFile).Read();

        Assert.Equal(2, code);
        Assert.Contains("SIMULATED", text, StringComparison.Ordinal);
        Assert.Contains("Unsupported", text, StringComparison.Ordinal);
        Assert.Equal(
            new[] { ServiceAuditStage.Requested, ServiceAuditStage.Completed },
            content.Entries.Select(e => e.Stage));
        Assert.Equal(OperationStatus.Unsupported, content.Entries[1].Status);
    }

    [Fact]
    public async Task An_accepted_clear_returns_zero()
    {
        var adapter = new MockVciAdapter { ResponseOverride = _ => [0x44] };
        await using var manager = new VciConnectionManager(adapter);
        await manager.ConnectAsync(SimulatedVehicles.Sedan.AdapterId, None);
        var output = new StringWriter();

        var code = await ClearDtcCommand.ClearAsync(manager, new InMemoryServiceAuditLog(), true, output, None);

        Assert.Equal(0, code);
        Assert.Contains("accepted", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("clear-dtc --simulate --confirm")]
    [InlineData("clear-dtc --audit a.jsonl --confirm")]
    [InlineData("clear-dtc --simulate --device x --audit a.jsonl")]
    [InlineData("clear-dtc --simulate --audit a.jsonl --yes")]
    [InlineData("clear-dtc --simulate --audit a.jsonl --bitrate 250")]
    [InlineData("clear-dtc --device socketcan:can0 --bitrate 250 --audit a.jsonl")]
    [InlineData("clear-dtc --device slcan:COM7 --bitrate 125 --audit a.jsonl")]
    [InlineData("clear-dtc --simulate --audit --confirm")]
    [InlineData("audit-report")]
    public async Task Wrong_arguments_print_the_usage(string line)
    {
        var (code, text) = await RunAsync(line.Split(' '));

        Assert.Equal(1, code);
        Assert.Contains("Usage:", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_audit_file_is_not_an_empty_history()
    {
        var (code, text) = await RunAsync("audit-report", AuditFile);

        Assert.Equal(2, code);
        Assert.Contains("No audit file", text, StringComparison.Ordinal);
    }

    private static async Task<(int Code, string Text)> RunAsync(params string[] args)
    {
        Assert.True(ClearDtcCommand.Handles(args));
        var output = new StringWriter();
        var code = await ClearDtcCommand.RunAsync(args, output, None);
        return (code, output.ToString());
    }
}
