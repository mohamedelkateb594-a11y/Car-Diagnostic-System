// OBD-II service 0A, emission-related trouble codes with permanent status. Read-only. Sources and what is
// unverified: SOURCES.md in this folder.
namespace Diagnostic.Protocols;

public static class Obd2PermanentDtcs
{
    public const byte ServiceId = 0x0A;

    /// <summary>The request is the single byte 0A.</summary>
    public static byte[] Request() => [ServiceId];

    /// <summary>
    /// Expects the CAN layout only: <c>4A</c>, a count byte, then exactly that many 2-byte codes.
    /// TEMPORARY DECISION: no normative source for the 4A layout was read (SOURCES.md), so anything else is
    /// invalid and yields no code: a truncated answer such as <c>4A 01 01</c> must not become a code. A
    /// rejection is never success; <c>7F 0A 11</c> means the ECU does not offer the service.
    /// </summary>
    public static ParseResult<IReadOnlyList<string>> ParseResponse(byte[] response)
    {
        var failure = ServiceResponse.CheckPositive<IReadOnlyList<string>>(response, ServiceId);
        if (failure is not null)
        {
            return failure;
        }

        if (response.Length < 2 || response.Length != 2 + (2 * response[1]))
        {
            return Invalid(response);
        }

        var codes = new List<string>(response[1]);
        for (var index = 2; index < response.Length; index += 2)
        {
            // 0000 is padding, not a code, so a count that includes it contradicts the content.
            if (response[index] == 0 && response[index + 1] == 0)
            {
                return Invalid(response);
            }

            codes.Add(Obd2Parser.DecodeDtc(response[index], response[index + 1]));
        }

        return ParseResult<IReadOnlyList<string>>.Ok(codes);
    }

    private static ParseResult<IReadOnlyList<string>> Invalid(byte[] response) =>
        ServiceResponse.Invalid<IReadOnlyList<string>>(
            $"Invalid permanent DTC response: {ServiceResponse.Hex(response)}");
}
