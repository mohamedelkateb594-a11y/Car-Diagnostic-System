using System.Runtime.Versioning;
using System.Text;

namespace Adapters.Vci.J2534;

/// <summary>One driver registered for J2534.</summary>
public sealed record J2534DeviceEntry(string Vendor, string Name, string LibraryPath);

/// <summary>Where the registered J2534 drivers are listed.</summary>
public interface IJ2534DeviceCatalog
{
    IReadOnlyList<J2534DeviceEntry> List();
}

/// <summary>
/// The Windows registry: every subkey of HKLM\SOFTWARE\PassThruSupport.04.04 is a driver with the values Name,
/// Vendor and FunctionLibrary (the DLL). The key of the process bitness is read, so a 64-bit process lists the
/// 64-bit drivers only. Entries whose DLL is missing are left out.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsRegistryJ2534Catalog : IJ2534DeviceCatalog
{
    private const string KeyPath = @"SOFTWARE\PassThruSupport.04.04";

    public IReadOnlyList<J2534DeviceEntry> List()
    {
        var entries = new List<J2534DeviceEntry>();
        using var root = Microsoft.Win32.RegistryKey.OpenBaseKey(
            Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Default);
        using var drivers = root.OpenSubKey(KeyPath);
        if (drivers is null)
        {
            return entries;
        }

        foreach (var subKeyName in drivers.GetSubKeyNames())
        {
            using var driver = drivers.OpenSubKey(subKeyName);
            var library = driver?.GetValue("FunctionLibrary") as string;
            if (string.IsNullOrWhiteSpace(library) || !File.Exists(library))
            {
                continue;
            }

            var name = driver?.GetValue("Name") as string;
            var vendor = driver?.GetValue("Vendor") as string;
            entries.Add(new J2534DeviceEntry(
                vendor?.Trim() ?? string.Empty,
                string.IsNullOrWhiteSpace(name) ? subKeyName : name.Trim(),
                library));
        }

        return entries;
    }
}

/// <summary>
/// J2534 drivers as CAN channel sources: <c>AutoCanVciAdapter</c> opens one, finds out whether the vehicle uses
/// 11-bit or 29-bit identifiers and reads every ECU through it. Every driver is reported as not verified on
/// hardware. Enumeration reads the registry only; no driver is loaded until a channel is opened.
/// </summary>
public sealed class J2534Provider : ICanChannelSourceProvider
{
    private readonly IJ2534DeviceCatalog? _catalog;
    private readonly Func<string, IJ2534Api> _load;
    private readonly J2534Options _options;
    private readonly bool _simulated;

    /// <param name="catalog">Null means the Windows registry (nothing on other systems).</param>
    /// <param name="loadDriver">Null means <see cref="J2534DllApi.Load"/>.</param>
    /// <param name="simulated">Only for tests that replace the driver: the channels are then labelled SIMULATED.</param>
    public J2534Provider(
        IJ2534DeviceCatalog? catalog = null,
        Func<string, IJ2534Api>? loadDriver = null,
        J2534Options? options = null,
        bool simulated = false)
    {
        _catalog = catalog;
        _load = loadDriver ?? (path => J2534DllApi.Load(path));
        _options = options ?? new J2534Options();
        _simulated = simulated;
    }

    public string Name => "J2534";

    public IReadOnlyList<CanChannelSource> Enumerate()
    {
        IReadOnlyList<J2534DeviceEntry> entries;
        try
        {
            entries = ListEntries();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }

        var used = new HashSet<string>(StringComparer.Ordinal);
        var sources = new List<CanChannelSource>();
        foreach (var entry in entries)
        {
            var slug = Slug($"{entry.Vendor} {entry.Name}");
            var id = $"j2534:{slug}";
            for (var n = 2; !used.Add(id); n++)
            {
                id = $"j2534:{slug}-{n}";
            }

            var label = string.IsNullOrWhiteSpace(entry.Vendor) ? entry.Name : $"{entry.Vendor} {entry.Name}";
            var path = entry.LibraryPath;
            sources.Add(new CanChannelSource(
                id,
                _simulated ? $"SIMULATED J2534 {label}" : $"J2534 {label} [not verified on hardware]",
                () => new J2534CanChannel(_load(path), _options),
                _simulated));
        }

        return sources;
    }

    private IReadOnlyList<J2534DeviceEntry> ListEntries()
    {
        if (_catalog is not null)
        {
            return _catalog.List();
        }

        return OperatingSystem.IsWindows() ? new WindowsRegistryJ2534Catalog().List() : [];
    }

    private static string Slug(string text)
    {
        var builder = new StringBuilder();
        foreach (var c in text.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                builder.Append(c);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        return slug.Length == 0 ? "device" : slug;
    }
}
