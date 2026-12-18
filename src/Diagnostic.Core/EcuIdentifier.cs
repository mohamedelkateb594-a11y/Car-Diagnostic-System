using Contracts;

namespace Diagnostic.Core;

/// <summary>
/// One discovered ECU together with what that ECU itself reported about its identity.
/// </summary>
/// <param name="Ecu">The discovery result (addresses as seen on the bus).</param>
/// <param name="InfoStatus">Status of the identification read for this ECU only.</param>
/// <param name="Info">
/// What the ECU sent (see <see cref="EcuInfo"/>). Null when no read was possible, for example when the adapter
/// cannot address this ECU. Fields the ECU did not provide say why; nothing is filled in.
/// </param>
/// <param name="Message">Why the read was incomplete, or null.</param>
public sealed record EcuIdentification(
    DiscoveredEcu Ecu, OperationStatus InfoStatus, EcuInfo? Info, string? Message);

/// <summary>
/// Reads the identification of every discovered ECU, one after the other, through the public
/// <see cref="IDiagnosticService"/> only (<c>DiscoverEcusAsync</c> and <c>ReadEcuInfoAsync</c>).
/// Not part of the shared contract.
/// </summary>
/// <remarks>
/// Temporary decision: no vehicle unit (engine, transmission, ...) is derived from a CAN address, because no
/// verified source maps addresses to units. Only values the ECU sent are reported. An ECU that is silent,
/// rejects the requests or cannot be addressed is listed with its own status and does not stop the others.
/// </remarks>
public sealed class EcuIdentifier
{
    private readonly IDiagnosticService _service;

    public EcuIdentifier(IDiagnosticService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
    }

    public async Task<OperationResult<IReadOnlyList<EcuIdentification>>> IdentifyAsync(
        Guid sessionId, CancellationToken ct)
    {
        var found = await _service.DiscoverEcusAsync(sessionId, ct).ConfigureAwait(false);
        if (found.Data is null)
        {
            return Build(found, found.Status, null, found.Message, found.ErrorCode);
        }

        var list = new List<EcuIdentification>();
        foreach (var ecu in found.Data)
        {
            if (!ecu.IsReadable)
            {
                list.Add(new EcuIdentification(
                    ecu, OperationStatus.Unsupported, null, "The adapter cannot address this ECU."));
                continue;
            }

            var info = await _service.ReadEcuInfoAsync(sessionId, ecu.EcuId, ct).ConfigureAwait(false);
            if (info.Status is OperationStatus.Cancelled or OperationStatus.NotConnected)
            {
                return Build(found, info.Status, null, info.Message, info.ErrorCode);
            }

            list.Add(new EcuIdentification(ecu, info.Status, info.Data, info.Message));
        }

        var incomplete = list.Where(i => i.InfoStatus != OperationStatus.Success).ToArray();
        if (incomplete.Length == 0)
        {
            return Build(found, found.Status, list, found.Message, found.ErrorCode);
        }

        var status = list.Any(i => i.InfoStatus is OperationStatus.Success or OperationStatus.PartialSuccess)
            ? OperationStatus.PartialSuccess
            : incomplete[0].InfoStatus;
        var message = string.Join("; ", incomplete.Select(i => $"{i.Ecu.EcuId}: {i.InfoStatus} {i.Message}"));
        return Build(found, status, list, message, "EcuIdentificationIncomplete");
    }

    private static OperationResult<IReadOnlyList<EcuIdentification>> Build(
        OperationResult<IReadOnlyList<DiscoveredEcu>> from,
        OperationStatus status,
        IReadOnlyList<EcuIdentification>? data,
        string? message,
        string? errorCode) =>
        new(status, data, message, errorCode, from.TimestampUtc, from.IsSimulated);
}
