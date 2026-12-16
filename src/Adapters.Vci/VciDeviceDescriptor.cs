using Contracts;

namespace Adapters.Vci;

/// <summary>
/// How much is known about a device. It decides how results are labelled: a simulated device is the only
/// kind whose results say IsSimulated, and nothing is called verified without a real hardware test.
/// </summary>
public enum VciVerificationLevel
{
    /// <summary>No real vehicle bus behind it (a virtual interface or a test double).</summary>
    Simulated = 0,

    /// <summary>A real device whose behaviour was never tested on hardware by this project.</summary>
    Unverified = 1,

    /// <summary>Tested on real hardware and a real vehicle. Set only together with a written test record.</summary>
    VerifiedOnHardware = 2,
}

/// <summary>One device that a provider found. <see cref="AdapterId"/> is what the Core uses to connect.</summary>
public sealed record VciDeviceDescriptor(
    string ProviderId,
    string DeviceId,
    string DisplayName,
    string Manufacturer,
    string Model,
    string FirmwareVersion,
    IReadOnlyList<string> SupportedProtocols,
    VciVerificationLevel Verification)
{
    /// <summary>Provider id and device id, for example socketcan:can0. Unique across providers.</summary>
    public string AdapterId => $"{ProviderId}:{DeviceId}";

    public bool IsSimulated => Verification == VciVerificationLevel.Simulated;

    /// <summary>
    /// The name shown to the user. A simulated device always says SIMULATED (the Core relies on that word), and
    /// a device that was not tested on hardware says so.
    /// </summary>
    public string DisplayText => Verification switch
    {
        VciVerificationLevel.Simulated =>
            DisplayName.Contains("SIMULATED", StringComparison.OrdinalIgnoreCase) ? DisplayName : $"SIMULATED {DisplayName}",
        VciVerificationLevel.Unverified => $"{DisplayName} [not verified on hardware]",
        _ => DisplayName,
    };

    public AdapterInfo ToAdapterInfo() =>
        new(AdapterId, DisplayText, Manufacturer, Model, FirmwareVersion, SupportedProtocols);
}
