using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core;

internal sealed record EcuInfoOutcome(OperationStatus Status, EcuInfo? Info, string? Message, string? ErrorCode);

/// <summary>
/// Reads ECU identification with the read-only services 22 and 09, one status per field. One instance
/// serves one read.
/// </summary>
/// <remarks>
/// Temporary decisions: both services use the addressing of the current connection, no diagnostic session
/// is opened, and response code 31 to service 22 means that the ECU does not offer the identifier. Confirm
/// with real hardware.
/// </remarks>
internal sealed class EcuInfoReader(
    Func<byte[], CancellationToken, Task<OperationResult<byte[]>>> send, int maxUnanswered)
{
    private const byte ServiceNotSupported = 0x11;
    private const byte RequestOutOfRange = 0x31;
    private const string NotRead = "not read after repeated communication failures";
    private const string FieldUnavailable = "FieldUnavailable";

    private static readonly (EcuInfoField Field, ushort Did)[] UdsFields =
    [
        (EcuInfoField.PartNumber, UdsIdentificationDid.SparePartNumber),
        (EcuInfoField.SoftwareVersion, UdsIdentificationDid.SoftwareVersionNumber),
        (EcuInfoField.HardwareNumber, UdsIdentificationDid.HardwareNumber),
        (EcuInfoField.Supplier, UdsIdentificationDid.SystemSupplierIdentifier),
    ];

    private static readonly (EcuInfoField Field, byte Pid, Func<byte[], ParseResult<IReadOnlyList<byte[]>>> Parse)[]
        Obd2Fields =
        [
            (EcuInfoField.CalibrationId, Obd2EcuInfo.CalibrationIdPid, Obd2EcuInfo.ParseCalibrationIds),
            (EcuInfoField.EcuName, Obd2EcuInfo.EcuNamePid, Obd2EcuInfo.ParseEcuName),
        ];

    private readonly List<Item> _items = [];

    /// <summary>Info is null only when the read was cancelled or the connection was lost.</summary>
    public async Task<EcuInfoOutcome> ReadAsync(string ecuId, CancellationToken ct)
    {
        var aborted = await ReadUdsFieldsAsync(ct).ConfigureAwait(false)
            ?? await ReadObd2FieldsAsync(ct).ConfigureAwait(false);
        return aborted ?? Summarise(ecuId);
    }

    private static bool IsAbort(OperationStatus status) =>
        status is OperationStatus.Cancelled or OperationStatus.NotConnected;

    private static EcuInfoOutcome Abort(OperationStatus status, string? message, string? errorCode) =>
        new(status, null, message, errorCode);

    private static bool IsRejection(byte[] response, byte code) =>
        response is [ServiceResponse.NegativeResponseId, UdsService.ReadDataByIdentifier, var received]
        && received == code;

    private async Task<EcuInfoOutcome?> ReadUdsFieldsAsync(CancellationToken ct)
    {
        var unanswered = 0;
        var lastStatus = OperationStatus.Timeout;
        string? lastErrorCode = null;
        var serviceRejected = false;
        foreach (var (field, did) in UdsFields)
        {
            var identifier = $"uds.did.{did:X4}";
            if (serviceRejected)
            {
                Add(
                    field,
                    identifier,
                    OperationStatus.Unsupported,
                    ServiceResponse.NegativeResponseErrorCode,
                    "not requested: the ECU does not support service 22");
                continue;
            }

            if (unanswered >= maxUnanswered)
            {
                Add(field, identifier, lastStatus, lastErrorCode, NotRead);
                continue;
            }

            var sent = await send(UdsRequest.ReadDataByIdentifier(did), ct).ConfigureAwait(false);
            if (IsAbort(sent.Status))
            {
                return Abort(sent.Status, sent.Message, sent.ErrorCode);
            }

            if (sent.Status is OperationStatus.Timeout or OperationStatus.TransportError)
            {
                unanswered++;
                lastStatus = sent.Status;
                lastErrorCode = sent.ErrorCode;
            }
            else
            {
                unanswered = 0;
            }

            if (sent.Status != OperationStatus.Success || sent.Data is null)
            {
                var status = sent.Status == OperationStatus.Success
                    ? OperationStatus.InvalidResponse
                    : sent.Status;
                Add(field, identifier, status, sent.ErrorCode, sent.Message);
                continue;
            }

            var parsed = UdsParser.ParseDataByIdentifier(sent.Data, did);
            if (parsed.Value is { } data)
            {
                AddValue(field, identifier, data);
                continue;
            }

            serviceRejected = IsRejection(sent.Data, ServiceNotSupported);
            Add(
                field,
                identifier,
                IsRejection(sent.Data, RequestOutOfRange) ? OperationStatus.Unsupported : parsed.Status,
                parsed.ErrorCode,
                parsed.Message);
        }

        return null;
    }

    private async Task<EcuInfoOutcome?> ReadObd2FieldsAsync(CancellationToken ct)
    {
        var support = await ExchangeAsync(
            Obd2EcuInfo.Request(Obd2EcuInfo.SupportPid), Obd2EcuInfo.ParseSupportedTypes, ct).ConfigureAwait(false);
        if (IsAbort(support.Status))
        {
            return Abort(support.Status, support.Message, support.ErrorCode);
        }

        foreach (var (field, pid, parse) in Obd2Fields)
        {
            var identifier = $"obd2.09.{pid:X2}";
            if (support.Value is null)
            {
                // Unknown support is never treated as support.
                Add(
                    field,
                    identifier,
                    support.Status,
                    support.ErrorCode,
                    $"the supported information types could not be read: {support.Message}");
                continue;
            }

            if (!support.Value.Contains(pid))
            {
                Add(
                    field,
                    identifier,
                    OperationStatus.Unsupported,
                    FieldUnavailable,
                    "not reported as supported by the ECU");
                continue;
            }

            var values = await ExchangeAsync(Obd2EcuInfo.Request(pid), parse, ct).ConfigureAwait(false);
            if (IsAbort(values.Status))
            {
                return Abort(values.Status, values.Message, values.ErrorCode);
            }

            if (values.Value is null)
            {
                Add(field, identifier, values.Status, values.ErrorCode, values.Message);
                continue;
            }

            foreach (var value in values.Value)
            {
                AddValue(field, identifier, value);
            }
        }

        return null;
    }

    private async Task<ParseResult<T>> ExchangeAsync<T>(
        byte[] request, Func<byte[], ParseResult<T>> parse, CancellationToken ct)
    {
        var sent = await send(request, ct).ConfigureAwait(false);
        if (sent.Status != OperationStatus.Success || sent.Data is null)
        {
            var status = sent.Status == OperationStatus.Success ? OperationStatus.InvalidResponse : sent.Status;
            return new ParseResult<T>(status, default, sent.Message, sent.ErrorCode);
        }

        return parse(sent.Data);
    }

    private void AddValue(EcuInfoField field, string identifier, byte[] data)
    {
        var raw = ServiceResponse.Hex(data);
        var text = EcuInfoText.Decode(data);
        if (text is null)
        {
            // The encoding of these identifiers is the manufacturer's choice, so nothing is guessed.
            Add(
                field,
                identifier,
                OperationStatus.PartialSuccess,
                "ValueNotText",
                "the data is not printable ASCII text; see the raw value",
                raw: raw);
        }
        else if (text.Length == 0)
        {
            Add(
                field,
                identifier,
                OperationStatus.InvalidResponse,
                ServiceResponse.InvalidResponseErrorCode,
                "the ECU returned an empty field",
                raw: raw);
        }
        else
        {
            Add(field, identifier, OperationStatus.Success, null, null, text, raw);
        }
    }

    private void Add(
        EcuInfoField field,
        string identifier,
        OperationStatus status,
        string? errorCode,
        string? message,
        string? value = null,
        string? raw = null) =>
        _items.Add(new Item(new EcuInfoEntry(field, status, value, raw, identifier, message), errorCode));

    private EcuInfoOutcome Summarise(string ecuId)
    {
        var info = new EcuInfo(ecuId, _items.Select(i => i.Entry).ToArray());
        var incomplete = _items.Where(i => i.Entry.Status != OperationStatus.Success).ToArray();
        if (incomplete.Length == 0)
        {
            return new EcuInfoOutcome(OperationStatus.Success, info, null, null);
        }

        // A failed field explains more than a field that the ECU does not offer.
        var cause = incomplete.FirstOrDefault(i => i.Entry.Status != OperationStatus.Unsupported) ?? incomplete[0];
        var hasData = _items.Any(
            i => i.Entry.Status is OperationStatus.Success or OperationStatus.PartialSuccess);
        return new EcuInfoOutcome(
            hasData ? OperationStatus.PartialSuccess : cause.Entry.Status,
            info,
            string.Join("; ", incomplete.Select(i => $"{i.Entry.Identifier}: {i.Entry.Status} {i.Entry.Message}")),
            cause.ErrorCode);
    }

    private sealed record Item(EcuInfoEntry Entry, string? ErrorCode);
}
