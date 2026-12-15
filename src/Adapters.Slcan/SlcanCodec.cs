using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Diagnostic.Protocols;

namespace Adapters.Slcan;

/// <summary>Text form of one classical CAN data frame.</summary>
public static class SlcanCodec
{
    private const int TimestampLength = 4;

    /// <summary>The transmit command, including the final CR.</summary>
    public static string Encode(CanFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var maxId = frame.IsExtended ? 0x1FFFFFFFu : 0x7FFu;
        if (frame.Id > maxId || frame.Data.Length > 8)
        {
            throw new ArgumentException("Not a classical CAN frame.", nameof(frame));
        }

        var id = frame.IsExtended ? $"T{frame.Id:X8}" : $"t{frame.Id:X3}";
        return $"{id}{frame.Data.Length}{Convert.ToHexString(frame.Data)}\r";
    }

    /// <summary>Reads a received line without its CR. Anything that is not a data frame gives false.</summary>
    public static bool TryDecode(string line, [NotNullWhen(true)] out CanFrame? frame)
    {
        ArgumentNullException.ThrowIfNull(line);
        frame = null;
        if (line.Length == 0 || line[0] is not ('t' or 'T'))
        {
            return false;
        }

        var extended = line[0] == 'T';
        var idLength = extended ? 8 : 3;
        var dataStart = 2 + idLength;
        if (line.Length < dataStart
            || !uint.TryParse(
                line.AsSpan(1, idLength), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id)
            || id > (extended ? 0x1FFFFFFFu : 0x7FFu))
        {
            return false;
        }

        var length = line[dataStart - 1] - '0';
        if (length is < 0 or > 8)
        {
            return false;
        }

        // An adapter with time stamps switched on appends four hex digits.
        var rest = line.Length - dataStart - (2 * length);
        if (rest is not (0 or TimestampLength) || !line.Skip(dataStart).All(char.IsAsciiHexDigit))
        {
            return false;
        }

        frame = new CanFrame(id, extended, Convert.FromHexString(line.AsSpan(dataStart, 2 * length)));
        return true;
    }
}
