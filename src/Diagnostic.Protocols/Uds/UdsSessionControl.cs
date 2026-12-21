// UDS DiagnosticSessionControl (0x10), default session only. Sources and what is unverified: SOURCES.md in this folder.
// Not implemented: any other session type (programming, extended, safety), the suppress-positive-response
// variant (bit 7 set), and security access. Starting the default session can end another active session on
// the ECU, so it is only sent on an explicit call.
namespace Diagnostic.Protocols;

/// <summary>
/// Positive answer to <c>10 01</c>. The two timing fields are kept as received.
/// </summary>
/// <param name="SessionType">Echo of the requested session type (0x01).</param>
/// <param name="P2ServerMaxRaw">Raw 16-bit field after the session type, high byte first.</param>
/// <param name="P2StarServerMaxRaw">Raw 16-bit field after P2ServerMaxRaw, high byte first.</param>
public sealed record UdsSessionInfo(byte SessionType, ushort P2ServerMaxRaw, ushort P2StarServerMaxRaw)
{
    /// <summary>
    /// UNVERIFIED conversion: one source (py-uds) states that P2Server_max is in milliseconds. A second source
    /// (pyudskit) agrees. Not checked against ISO 14229-1.
    /// </summary>
    public TimeSpan P2ServerMax => TimeSpan.FromMilliseconds(P2ServerMaxRaw);

    /// <summary>
    /// UNVERIFIED conversion: py-uds states that P2*Server_max is encoded in units of 10 ms. Other pages found
    /// (pyudskit, a simulator page) show or imply plain milliseconds, so the sources CONFLICT. Not checked
    /// against ISO 14229-1. Do not use this value to bound a wait until the unit is confirmed.
    /// </summary>
    public TimeSpan P2StarServerMaxIfTenMillisecondUnits => TimeSpan.FromMilliseconds(P2StarServerMaxRaw * 10.0);
}

public static class UdsSessionControl
{
    public const byte ServiceId = 0x10;

    /// <summary>diagnosticSessionType defaultSession.</summary>
    public const byte DefaultSession = 0x01;

    private const int ResponseLength = 6;

    /// <summary>10 01. The suppress-positive-response bit is never set: the transport expects one reply.</summary>
    public static byte[] StartDefaultSession() => [ServiceId, DefaultSession];

    /// <summary>
    /// Layout expected: 50 01 P2High P2Low P2StarHigh P2StarLow (exactly 6 bytes). Anything else, including a
    /// different echoed session type, is <c>InvalidResponse</c>; a negative response is never success.
    /// </summary>
    public static ParseResult<UdsSessionInfo> ParseDefaultSessionResponse(byte[] response)
    {
        var failure = ServiceResponse.CheckPositive<UdsSessionInfo>(response, ServiceId);
        if (failure is not null)
        {
            return failure;
        }

        if (response.Length != ResponseLength || response[1] != DefaultSession)
        {
            return ServiceResponse.Invalid<UdsSessionInfo>(
                $"Invalid DiagnosticSessionControl response: {ServiceResponse.Hex(response)}");
        }

        return ParseResult<UdsSessionInfo>.Ok(
            new UdsSessionInfo(
                response[1],
                (ushort)((response[2] << 8) | response[3]),
                (ushort)((response[4] << 8) | response[5])));
    }
}
