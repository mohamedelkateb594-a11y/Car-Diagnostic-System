namespace Adapters.Vci.J2534;

/// <summary>
/// The J2534 functions this project uses, one call each, with the status code of the driver as the result.
/// <see cref="J2534DllApi"/> calls a real driver DLL; tests use a fake. Calls are not thread-safe: the
/// channel serialises them.
/// </summary>
public interface IJ2534Api : IDisposable
{
    /// <summary>PassThruOpen with the default device.</summary>
    int Open(out uint deviceId);

    int Close(uint deviceId);

    int Connect(uint deviceId, uint protocolId, uint flags, uint baudRate, out uint channelId);

    int Disconnect(uint channelId);

    /// <summary>
    /// PassThruReadMsgs. Appends what was read to <paramref name="received"/>, also when the status is a timeout or
    /// an empty buffer. Timeout 0 returns at once.
    /// </summary>
    int ReadMsgs(uint channelId, uint protocolId, int maxMessages, uint timeoutMs, List<J2534Message> received);

    /// <summary>PassThruWriteMsgs with one message. A call that queued nothing is reported as Timeout.</summary>
    int WriteMsg(uint channelId, J2534Message message, uint timeoutMs);

    /// <summary>A pass filter whose mask and pattern are zero, so every message of the protocol passes.</summary>
    int StartPassAllFilter(uint channelId, uint protocolId, uint txFlags, out uint filterId);

    int ClearRxBuffer(uint channelId);

    /// <summary>PassThruGetLastError: the driver's text for the last failed call, or an empty string.</summary>
    string GetLastError();
}
