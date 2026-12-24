using Adapters.Mock;
using Contracts;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: a truncated 03 or 07 answer never reaches the caller of the diagnostic service as a code.</summary>
public class TruncatedDtcTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Theory]
    [InlineData("430101", "47010420", "P0420", OperationStatus.PartialSuccess)]
    [InlineData("43010133", "470104", "P0133", OperationStatus.PartialSuccess)]
    [InlineData("430101", "470104", "", OperationStatus.InvalidResponse)]
    public async Task Only_the_complete_answer_contributes_codes(
        string stored, string pending, string expected, OperationStatus status)
    {
        var adapter = new MockVciAdapter
        {
            ResponseOverride = request => request switch
            {
                [0x03] => Convert.FromHexString(stored),
                [0x07] => Convert.FromHexString(pending),
                _ => null,
            },
        };
        await using var manager = new VciConnectionManager(adapter);
        var service = new DiagnosticService(manager);
        var session = await service.StartSessionAsync(SimulatedVehicles.Sedan.AdapterId, null, None);
        Assert.NotNull(session.Data);

        var result = await service.ReadDtcsAsync(session.Data.SessionId, DiagnosticService.Obd2EcuId, None);

        Assert.Equal(status, result.Status);
        Assert.Equal(expected, string.Join(',', (result.Data ?? []).Select(d => d.Code)));
    }
}
