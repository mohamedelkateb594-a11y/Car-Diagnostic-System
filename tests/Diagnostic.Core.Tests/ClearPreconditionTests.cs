using System.Collections.Concurrent;
using Adapters.Mock;
using Contracts;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: the vehicle speed precondition of Clear DTC, with scripted simulated responses.</summary>
public class ClearPreconditionTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Theory]
    [InlineData("410D01")]
    [InlineData("410DFF")]
    public async Task A_moving_vehicle_is_not_cleared_and_the_refusal_is_recorded(string speed)
    {
        var seen = new ConcurrentQueue<byte[]>();
        await using var manager = await ConnectAsync(Convert.FromHexString(speed), seen);
        var log = new InMemoryServiceAuditLog();

        var result = await new DtcClearer(manager, log).ClearAsync(true, None);

        Assert.Equal(OperationStatus.SafetyPreconditionFailed, result.Status);
        Assert.Equal(DtcClearer.VehicleMovingCode, result.ErrorCode);
        Assert.False(result.Data);
        Assert.Equal(new[] { "010D" }, seen.Select(Convert.ToHexString));
        Assert.Equal(
            new[] { ServiceAuditStage.Requested, ServiceAuditStage.Refused }, log.Snapshot().Select(e => e.Stage));
        Assert.Contains(
            "clear not sent (VehicleMoving)", ServiceAuditReport.Format(log.Snapshot()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("410D00")] // stationary
    [InlineData("7F0112")] // speed not supported
    [InlineData("410D")] // truncated
    [InlineData("410C10")] // another parameter
    public async Task A_stationary_or_unreadable_speed_does_not_block_the_clear(string speed)
    {
        var seen = new ConcurrentQueue<byte[]>();
        await using var manager = await ConnectAsync(Convert.FromHexString(speed), seen);

        var result = await new DtcClearer(manager).ClearAsync(true, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(new[] { "010D", "04" }, seen.Select(Convert.ToHexString));
    }

    private static async Task<VciConnectionManager> ConnectAsync(byte[] speed, ConcurrentQueue<byte[]> seen)
    {
        var adapter = new MockVciAdapter
        {
            ResponseOverride = request =>
            {
                seen.Enqueue(request);
                return request[0] == 0x04 ? [0x44] : speed;
            },
        };
        var manager = new VciConnectionManager(adapter);
        var connected = await manager.ConnectAsync(SimulatedVehicles.Sedan.AdapterId, None);
        Assert.Equal(OperationStatus.Success, connected.Status);
        return manager;
    }
}
