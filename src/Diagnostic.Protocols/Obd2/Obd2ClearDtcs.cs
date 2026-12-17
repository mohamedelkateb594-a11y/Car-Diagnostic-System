// OBD-II service 04, clear diagnostic trouble codes and stored values. Sources and what is unverified: ../SOURCES.md.
// This service CHANGES the vehicle: it clears stored trouble codes and turns the check engine light off, and it
// may also reset other stored values (freeze frame, readiness monitors). It is only sent on an explicit,
// confirmed call (see DtcClearer in Diagnostic.Core).
namespace Diagnostic.Protocols;

public static class Obd2ClearDtcs
{
    public const byte ServiceId = 0x04;

    /// <summary>The request is the single byte 04.</summary>
    public static byte[] Request() => [ServiceId];

    /// <summary>
    /// Expects exactly <c>44</c>. A rejection is never success. Success only means that the ECU accepted the
    /// request: read the codes again to see what was cleared.
    /// </summary>
    public static ParseResult<bool> ParseResponse(byte[] response)
    {
        var failure = ServiceResponse.CheckPositive<bool>(response, ServiceId);
        if (failure is not null)
        {
            return failure;
        }

        return response.Length == 1
            ? ParseResult<bool>.Ok(true)
            : ServiceResponse.Invalid<bool>($"Invalid clear trouble codes response: {ServiceResponse.Hex(response)}");
    }
}
