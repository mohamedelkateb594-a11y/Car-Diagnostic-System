namespace Adapters.Vci.J2534;

/// <summary>Return codes of the J2534 functions. Values: see SOURCES.md.</summary>
public static class J2534Status
{
    public const int NoError = 0;
    public const int NotSupported = 1;
    public const int InvalidChannelId = 2;
    public const int InvalidProtocolId = 3;
    public const int NullParameter = 4;
    public const int InvalidIoctlValue = 5;
    public const int InvalidFlags = 6;
    public const int Failed = 7;
    public const int DeviceNotConnected = 8;
    public const int Timeout = 9;
    public const int InvalidMsg = 10;
    public const int InvalidTimeInterval = 11;
    public const int ExceededLimit = 12;
    public const int InvalidMsgId = 13;
    public const int DeviceInUse = 14;
    public const int InvalidIoctlId = 15;
    public const int BufferEmpty = 16;
    public const int BufferFull = 17;
    public const int BufferOverflow = 18;
    public const int PinInvalid = 19;
    public const int ChannelInUse = 20;
    public const int MsgProtocolId = 21;
    public const int InvalidFilterId = 22;
    public const int NoFlowControl = 23;
    public const int NotUnique = 24;
    public const int InvalidBaudrate = 25;
    public const int InvalidDeviceId = 26;

    public static string Name(int status) => status switch
    {
        NoError => "NoError",
        NotSupported => "NotSupported",
        InvalidChannelId => "InvalidChannelId",
        InvalidProtocolId => "InvalidProtocolId",
        NullParameter => "NullParameter",
        InvalidIoctlValue => "InvalidIoctlValue",
        InvalidFlags => "InvalidFlags",
        Failed => "Failed",
        DeviceNotConnected => "DeviceNotConnected",
        Timeout => "Timeout",
        InvalidMsg => "InvalidMsg",
        InvalidTimeInterval => "InvalidTimeInterval",
        ExceededLimit => "ExceededLimit",
        InvalidMsgId => "InvalidMsgId",
        DeviceInUse => "DeviceInUse",
        InvalidIoctlId => "InvalidIoctlId",
        BufferEmpty => "BufferEmpty",
        BufferFull => "BufferFull",
        BufferOverflow => "BufferOverflow",
        PinInvalid => "PinInvalid",
        ChannelInUse => "ChannelInUse",
        MsgProtocolId => "MsgProtocolId",
        InvalidFilterId => "InvalidFilterId",
        NoFlowControl => "NoFlowControl",
        NotUnique => "NotUnique",
        InvalidBaudrate => "InvalidBaudrate",
        InvalidDeviceId => "InvalidDeviceId",
        _ => $"Unknown({status})",
    };
}

/// <summary>Protocol ids, flags and function ids used here. Values: see SOURCES.md.</summary>
public static class J2534Constants
{
    /// <summary>Raw CAN. The ISO 15765 protocol of the driver is not used: ISO-TP is done by this project.</summary>
    public const uint ProtocolCan = 5;

    /// <summary>PassThruConnect flag: accept both 11-bit and 29-bit identifiers on the channel.</summary>
    public const uint ConnectCanIdBoth = 0x800;

    /// <summary>TxFlags of a message with a 29-bit identifier.</summary>
    public const uint TxCan29BitId = 0x100;

    /// <summary>RxStatus: the message is a copy of one that was transmitted (loopback), not received.</summary>
    public const uint RxTxMsgType = 0x1;

    /// <summary>RxStatus: the received message has a 29-bit identifier.</summary>
    public const uint RxCan29BitId = 0x100;

    public const uint FilterTypePass = 1;

    /// <summary>Ioctl id that clears the receive buffer of a channel.</summary>
    public const uint IoctlClearRxBuffer = 8;
}

/// <summary>A J2534 function that returned an error. The driver's own text is added when it gives one.</summary>
public sealed class J2534Exception : IOException
{
    public J2534Exception(string function, int status, string? driverText)
        : base(Describe(function, status, driverText))
    {
        Function = function;
        Status = status;
    }

    public string Function { get; }

    public int Status { get; }

    private static string Describe(string function, int status, string? driverText) =>
        string.IsNullOrWhiteSpace(driverText)
            ? $"J2534 {function} failed: {J2534Status.Name(status)} ({status})."
            : $"J2534 {function} failed: {J2534Status.Name(status)} ({status}): {driverText}";
}
