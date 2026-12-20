// OBD-II service 0A, emission-related trouble codes with permanent status. Read-only. Sources and what is
// unverified: SOURCES.md in this folder.
namespace Diagnostic.Protocols;

public static class Obd2PermanentDtcs
{
    public const byte ServiceId = 0x0A;

    /// <summary>The request is the single byte 0A.</summary>
    public static byte[] Request() => [ServiceId];

    /// <summary>
    /// Expects <c>4A</c> followed by the same code layout as service 03 (a count byte on CAN, or pairs only).
    /// TEMPORARY DECISION: the layout of the 4A answer is assumed to equal the 43 answer; no source stated it
    /// in words. A rejection is never success; <c>7F 0A 11</c> means the ECU does not offer the service.
    /// </summary>
    public static ParseResult<IReadOnlyList<string>> ParseResponse(byte[] response) =>
        Obd2Parser.ParseDtcs(response, ServiceId);
}
