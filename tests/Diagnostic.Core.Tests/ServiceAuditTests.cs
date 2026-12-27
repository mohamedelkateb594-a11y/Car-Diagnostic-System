using System.Collections.Concurrent;
using Adapters.Mock;
using Contracts;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: the audit of Clear DTC with scripted simulated responses. No real clear is performed.</summary>
public sealed class ServiceAuditTests : IDisposable
{
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"audit-{Guid.NewGuid():N}");
    private readonly ConcurrentQueue<byte[]> _seen = new();

    private string LogPath => Path.Combine(_folder, "audit.jsonl");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_refusal_is_recorded_and_nothing_is_sent()
    {
        await using var manager = await ConnectAsync([0x44]);
        var log = new InMemoryServiceAuditLog();

        await new DtcClearer(manager, log).ClearAsync(false, None);

        var entry = Assert.Single(log.Snapshot());
        Assert.Equal(ServiceAuditStage.Refused, entry.Stage);
        Assert.Equal(DtcClearer.ConfirmationRequiredCode, entry.ErrorCode);
        Assert.Empty(_seen);
    }

    [Theory]
    [InlineData("44", OperationStatus.Success, "accepted by the ECU")]
    [InlineData("7F0422", OperationStatus.Failed, "not done (Failed, NegativeResponse)")]
    [InlineData("00", OperationStatus.InvalidResponse, "unknown (InvalidResponse)")]
    public async Task Request_and_result_are_recorded_and_reported(string answer, OperationStatus status, string text)
    {
        await using var manager = await ConnectAsync(Convert.FromHexString(answer));
        var log = new InMemoryServiceAuditLog();

        await new DtcClearer(manager, log).ClearAsync(true, None);

        var entries = log.Snapshot();
        Assert.Equal(new[] { ServiceAuditStage.Requested, ServiceAuditStage.Completed }, entries.Select(e => e.Stage));
        Assert.Equal(entries[0].OperationId, entries[1].OperationId);
        Assert.Equal(status, entries[1].Status);
        Assert.Equal(SimulatedVehicles.Sedan.AdapterId, entries[1].AdapterId);
        Assert.All(entries, e => Assert.True(e.IsSimulated));
        var report = ServiceAuditReport.Format(entries);
        Assert.Contains("SIMULATED", report, StringComparison.Ordinal);
        Assert.Contains(text, report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_the_request_cannot_be_recorded_nothing_is_sent()
    {
        await using var manager = await ConnectAsync([0x44]);

        var result = await new DtcClearer(manager, new FailingLog(ServiceAuditStage.Requested)).ClearAsync(true, None);

        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.Equal(DtcClearer.AuditUnavailableCode, result.ErrorCode);
        Assert.Empty(_seen);
    }

    [Fact]
    public async Task A_log_failure_after_sending_keeps_the_answer_of_the_ecu()
    {
        await using var manager = await ConnectAsync([0x44]);

        var result = await new DtcClearer(manager, new FailingLog(ServiceAuditStage.Completed)).ClearAsync(true, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(result.Data);
        Assert.Contains("could not be written", result.Message, StringComparison.Ordinal);
        Assert.Equal(new[] { "010D", "04" }, _seen.Select(Convert.ToHexString));
    }

    [Fact]
    public async Task The_file_log_survives_a_new_instance()
    {
        await using var manager = await ConnectAsync([0x44]);

        await new DtcClearer(manager, new FileServiceAuditLog(LogPath)).ClearAsync(true, None);
        var content = new FileServiceAuditLog(LogPath).Read();

        Assert.Equal(0, content.DamagedLines);
        Assert.Equal(2, content.Entries.Count);
        Assert.Equal(OperationStatus.Success, content.Entries[1].Status);
    }

    [Fact]
    public void A_cut_line_is_counted_and_does_not_swallow_the_next_entry()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(LogPath, "{\"OperationId\":\"cut");
        var log = new FileServiceAuditLog(LogPath);

        log.Record(Requested());
        var content = log.Read();

        Assert.Equal(1, content.DamagedLines);
        Assert.Single(content.Entries);
        var report = ServiceAuditReport.Format(content.Entries, content.DamagedLines);
        Assert.Contains("no outcome recorded", report, StringComparison.Ordinal);
        Assert.Contains("1 damaged line(s)", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_log_that_cannot_be_written_blocks_the_clear()
    {
        Directory.CreateDirectory(_folder);
        await using var manager = await ConnectAsync([0x44]);

        // The path is a folder, so it cannot be opened as a file.
        var result = await new DtcClearer(manager, new FileServiceAuditLog(_folder)).ClearAsync(true, None);

        Assert.Equal(DtcClearer.AuditUnavailableCode, result.ErrorCode);
        Assert.Empty(_seen);
    }

    [Fact]
    public void A_missing_file_is_an_empty_log()
    {
        var content = new FileServiceAuditLog(LogPath).Read();

        Assert.Empty(content.Entries);
        Assert.Contains("No operations recorded.", ServiceAuditReport.Format(content.Entries), StringComparison.Ordinal);
    }

    private static ServiceAuditEntry Requested() => new(
        Guid.NewGuid(), DateTimeOffset.UnixEpoch, DtcClearer.AuditFunction, ServiceAuditStage.Requested,
        null, true, null, null);

    private async Task<VciConnectionManager> ConnectAsync(byte[] answer)
    {
        var adapter = new MockVciAdapter
        {
            ResponseOverride = request =>
            {
                _seen.Enqueue(request);
                return answer;
            },
        };
        var manager = new VciConnectionManager(adapter);
        var connected = await manager.ConnectAsync(SimulatedVehicles.Sedan.AdapterId, None);
        Assert.Equal(OperationStatus.Success, connected.Status);
        return manager;
    }

    private sealed class FailingLog(ServiceAuditStage stage) : IServiceAuditLog
    {
        public void Record(ServiceAuditEntry entry)
        {
            if (entry.Stage == stage)
            {
                throw new IOException("TEST DATA: disk full");
            }
        }
    }
}
