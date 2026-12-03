// Read-only ECU identification. Identifiers and layouts: see SOURCES.md.
using System.Text;

namespace Diagnostic.Protocols;

/// <summary>Standardised UDS data identifiers. An ECU may implement any subset of them.</summary>
public static class UdsIdentificationDid
{
    public const ushort SparePartNumber = 0xF187;
    public const ushort SoftwareVersionNumber = 0xF189;
    public const ushort SystemSupplierIdentifier = 0xF18A;
    public const ushort HardwareNumber = 0xF191;
}

/// <summary>Service 09 information types that describe the ECU.</summary>
public static class Obd2EcuInfo
{
    public const byte SupportPid = 0x00;
    public const byte CalibrationIdPid = 0x04;
    public const byte EcuNamePid = 0x0A;
    private const int CalibrationIdLength = 16;
    private const int EcuNameLength = 20;

    public static byte[] Request(byte pid) => [Obd2Service.VehicleInformation, pid];

    /// <summary>Decodes the support bitmap for information types 01 to 20.</summary>
    public static ParseResult<IReadOnlySet<byte>> ParseSupportedTypes(byte[] response)
    {
        var failure = ServiceResponse.CheckPositive<IReadOnlySet<byte>>(response, Obd2Service.VehicleInformation);
        if (failure is not null)
        {
            return failure;
        }

        if (response.Length != 6 || response[1] != SupportPid)
        {
            return ServiceResponse.Invalid<IReadOnlySet<byte>>(
                $"Invalid supported-information response: {ServiceResponse.Hex(response)}");
        }

        var supported = new HashSet<byte>();
        for (var index = 0; index < 32; index++)
        {
            if ((response[2 + (index / 8)] & (0x80 >> (index % 8))) != 0)
            {
                supported.Add((byte)(index + 1));
            }
        }

        return ParseResult<IReadOnlySet<byte>>.Ok(supported);
    }

    /// <summary>Returns the 16-byte calibration identification items as received.</summary>
    public static ParseResult<IReadOnlyList<byte[]>> ParseCalibrationIds(byte[] response) =>
        ParseItems(response, CalibrationIdPid, CalibrationIdLength);

    /// <summary>Returns the 20-byte ECU name items as received.</summary>
    public static ParseResult<IReadOnlyList<byte[]>> ParseEcuName(byte[] response) =>
        ParseItems(response, EcuNamePid, EcuNameLength);

    // Temporary decision (as for the VIN): the source gives fixed-length items; a leading item count
    // byte is also accepted. Confirm the layout with real hardware.
    private static ParseResult<IReadOnlyList<byte[]>> ParseItems(byte[] response, byte pid, int itemLength)
    {
        var failure = ServiceResponse.CheckPositive<IReadOnlyList<byte[]>>(response, Obd2Service.VehicleInformation);
        if (failure is not null)
        {
            return failure;
        }

        if (response.Length >= 2 && response[1] == pid)
        {
            var hasCount = (response.Length - 2) % itemLength == 1;
            var start = hasCount ? 3 : 2;
            var length = response.Length - start;
            if (length >= itemLength
                && length % itemLength == 0
                && (!hasCount || response[2] == length / itemLength))
            {
                return ParseResult<IReadOnlyList<byte[]>>.Ok(response[start..].Chunk(itemLength).ToArray());
            }
        }

        return ServiceResponse.Invalid<IReadOnlyList<byte[]>>(
            $"Invalid response for information type {pid:X2}: {ServiceResponse.Hex(response)}");
    }
}

public static class EcuInfoText
{
    /// <summary>
    /// Removes outer 00 padding and outer spaces. Returns null when the rest is not printable ASCII, and an
    /// empty string when nothing remains. No character is replaced or guessed.
    /// </summary>
    public static string? Decode(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var start = 0;
        var end = data.Length;
        while (start < end && data[start] == 0)
        {
            start++;
        }

        while (end > start && data[end - 1] == 0)
        {
            end--;
        }

        for (var index = start; index < end; index++)
        {
            if (data[index] is < 0x20 or > 0x7E)
            {
                return null;
            }
        }

        return Encoding.ASCII.GetString(data, start, end - start).Trim(' ');
    }
}
