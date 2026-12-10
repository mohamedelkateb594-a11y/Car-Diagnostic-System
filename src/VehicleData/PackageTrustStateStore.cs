using System.Text.Json;

namespace VehicleData;

/// <summary>
/// Persists the highest package/keyset versions accepted (anti-rollback counter). A missing file means a fresh
/// install (0, 0). An unreadable file throws <see cref="InvalidDataException"/>: the caller must fail closed,
/// because silently resetting the counter would disable the rollback check.
/// Limit (by design, see PACKAGE_SIGNING_DESIGN.md): someone with write access to this file can lower the counter.
/// </summary>
public sealed class PackageTrustStateStore
{
    private readonly string _path;

    public PackageTrustStateStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    public PackageTrustState Load()
    {
        if (!File.Exists(_path))
            return new PackageTrustState(0, 0);

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(_path));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("highest_package_version", out var p) || !p.TryGetInt32(out var package)
                || !root.TryGetProperty("highest_keyset_version", out var k) || !k.TryGetInt32(out var keyset)
                || package < 0 || keyset < 0)
                throw new InvalidDataException("Package trust state file is malformed.");
            return new PackageTrustState(package, keyset);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Package trust state file is not valid JSON.", ex);
        }
    }

    /// <summary>Stores the larger of the saved and given values, so a counter can never go down through this API.</summary>
    public void Raise(PackageTrustState accepted)
    {
        var current = Load();
        var next = new PackageTrustState(
            Math.Max(current.HighestPackageVersion, accepted.HighestPackageVersion),
            Math.Max(current.HighestKeysetVersion, accepted.HighestKeysetVersion));

        var dir = Path.GetDirectoryName(_path) ?? Directory.GetCurrentDirectory();
        Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, Path.GetFileName(_path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        var json = "{\"highest_package_version\":" + next.HighestPackageVersion
            + ",\"highest_keyset_version\":" + next.HighestKeysetVersion + "}";
        try
        {
            File.WriteAllText(temp, json);
            if (File.Exists(_path))
                File.Replace(temp, _path, null);
            else
                File.Move(temp, _path);
        }
        catch
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            throw;
        }
    }
}
