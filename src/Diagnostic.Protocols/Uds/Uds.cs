// Read-only UDS foundations. Service and status-bit values: see ../SOURCES.md.
// Not implemented: sessions, security access, and every state-changing service.
// TesterPresent (0x3E) with sub-function 0x00 is a keep-alive without diagnostic action.
// Response-pending (0x78) waiting lives in the ISO-TP transport.
namespace Diagnostic.Protocols;

public static class UdsService
{
    public const byte ReadDtcInformation = 0x19;
    public const byte ReadDataByIdentifier = 0x22;
    public const byte TesterPresent = 0x3E;
    public const byte ReportNumberOfDtcByStatusMask = 0x01;
    public const byte ReportDtcByStatusMask = 0x02;

    /// <summary>The only defined TesterPresent sub-function (zeroSubFunction).</summary>
    public const byte TesterPresentZeroSubFunction = 0x00;
}

public static class UdsRequest
{
    /// <summary>The caller supplies the identifier from a verified vehicle definition.</summary>
    public static byte[] ReadDataByIdentifier(ushort identifier) =>
        [UdsService.ReadDataByIdentifier, (byte)(identifier >> 8), (byte)(identifier & 0xFF)];

    public static byte[] CountDtcsByStatusMask(byte statusMask) =>
        [UdsService.ReadDtcInformation, UdsService.ReportNumberOfDtcByStatusMask, statusMask];

    public static byte[] ReadDtcsByStatusMask(byte statusMask) =>
        [UdsService.ReadDtcInformation, UdsService.ReportDtcByStatusMask, statusMask];

    /// <summary>
    /// 3E 00: the server must answer 7E 00. The variant that suppresses the positive response (bit 7 set) is
    /// deliberately not offered: the transport waits for one reply to every request.
    /// </summary>
    public static byte[] TesterPresent() =>
        [UdsService.TesterPresent, UdsService.TesterPresentZeroSubFunction];
}

public sealed record UdsDtc(string Code, byte StatusByte)
{
    public bool IsPending => (StatusByte & 0x04) != 0;

    public bool IsConfirmed => (StatusByte & 0x08) != 0;
}

/// <summary>The format identifier is reported as received; it is not interpreted.</summary>
public sealed record UdsDtcCount(byte StatusAvailabilityMask, byte FormatIdentifier, int Count);

public static class UdsParser
{
    public static ParseResult<byte[]> ParseDataByIdentifier(byte[] response, ushort identifier)
    {
        var failure = ServiceResponse.CheckPositive<byte[]>(response, UdsService.ReadDataByIdentifier);
        if (failure is not null)
        {
            return failure;
        }

        if (response.Length < 4 || ((response[1] << 8) | response[2]) != identifier)
        {
            return ServiceResponse.Invalid<byte[]>(
                $"The response does not hold data for identifier {identifier:X4}.");
        }

        return ParseResult<byte[]>.Ok(response[3..]);
    }

    /// <summary>
    /// Expects exactly 7E 00 (answer to 3E 00). A rejection is never success; any other layout is invalid.
    /// </summary>
    public static ParseResult<bool> ParseTesterPresent(byte[] response)
    {
        var failure = ServiceResponse.CheckPositive<bool>(response, UdsService.TesterPresent);
        if (failure is not null)
        {
            return failure;
        }

        if (response.Length != 2 || response[1] != UdsService.TesterPresentZeroSubFunction)
        {
            return ServiceResponse.Invalid<bool>(
                $"Invalid TesterPresent response: {ServiceResponse.Hex(response)}");
        }

        return ParseResult<bool>.Ok(true);
    }

    /// <summary>Layout: 59 01 availabilityMask formatIdentifier countHigh countLow (see ../SOURCES.md).</summary>
    public static ParseResult<UdsDtcCount> ParseDtcCountByStatusMask(byte[] response)
    {
        var failure = ServiceResponse.CheckPositive<UdsDtcCount>(response, UdsService.ReadDtcInformation);
        if (failure is not null)
        {
            return failure;
        }

        // Bit 7 of the sub-function echoes the suppress-response bit; only the report type is compared.
        if (response.Length != 6 || (response[1] & 0x7F) != UdsService.ReportNumberOfDtcByStatusMask)
        {
            return ServiceResponse.Invalid<UdsDtcCount>(
                $"Invalid DTC count response: {ServiceResponse.Hex(response)}");
        }

        return ParseResult<UdsDtcCount>.Ok(
            new UdsDtcCount(response[2], response[3], (response[4] << 8) | response[5]));
    }

    /// <summary>Layout assumed: 59 02 availabilityMask, then 3 DTC bytes and 1 status byte per record.</summary>
    public static ParseResult<IReadOnlyList<UdsDtc>> ParseDtcsByStatusMask(byte[] response)
    {
        var failure = ServiceResponse.CheckPositive<IReadOnlyList<UdsDtc>>(response, UdsService.ReadDtcInformation);
        if (failure is not null)
        {
            return failure;
        }

        if (response.Length < 3
            || response[1] != UdsService.ReportDtcByStatusMask
            || (response.Length - 3) % 4 != 0)
        {
            return ServiceResponse.Invalid<IReadOnlyList<UdsDtc>>(
                $"Invalid DTC information response: {ServiceResponse.Hex(response)}");
        }

        var records = new List<UdsDtc>();
        for (var index = 3; index < response.Length; index += 4)
        {
            var code = $"{Obd2Parser.DecodeDtc(response[index], response[index + 1])}-{response[index + 2]:X2}";
            records.Add(new UdsDtc(code, response[index + 3]));
        }

        return ParseResult<IReadOnlyList<UdsDtc>>.Ok(records);
    }
}
