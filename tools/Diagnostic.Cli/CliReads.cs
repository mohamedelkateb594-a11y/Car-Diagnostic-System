namespace Diagnostic.Cli;

/// <summary>Optional read-only requests made for every ECU that answered the scan.</summary>
public sealed record CliReads(
    bool Info = false,
    bool FreezeFrame = false,
    bool Monitors = false,
    bool UdsDtcs = false,
    ushort? Identifier = null,
    bool Parameters = false,
    bool UdsCount = false,
    bool UdsPing = false);
