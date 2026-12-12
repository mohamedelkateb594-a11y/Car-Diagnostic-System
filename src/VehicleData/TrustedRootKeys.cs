using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VehicleData;

/// <param name="Role">"active" (signs the current key sets) or "backup" (kept offline, only used after a compromise).</param>
/// <param name="FingerprintSha256">Lower-case hex SHA-256 of the 32 raw public key bytes, for out-of-band comparison.</param>
public sealed record TrustedRootKey(string Id, string Role, byte[] PublicKey, string FingerprintSha256);

/// <summary>
/// The root PUBLIC keys the application trusts for update packages, read from data/trust/root-public-keys.json.
/// Only public keys belong in that file: a file that contains private key material is rejected on load.
/// With no keys provisioned, <see cref="HasKeys"/> is false and no update package can be verified (fail closed).
/// Procedure: docs/vehicle-data/KEY_MANAGEMENT.md. Codes: TRUST_NOT_FOUND, TRUST_UNREADABLE, TRUST_TOO_LARGE,
/// TRUST_NOT_JSON, TRUST_FORMAT_UNSUPPORTED, TRUST_INVALID (all thrown as <see cref="VehicleDefinitionFormatException"/>).
/// </summary>
public sealed class TrustedRootKeys
{
    public const int MaxFileBytes = 16 * 1024;

    private static readonly Regex IdPattern = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);

    private TrustedRootKeys(IReadOnlyList<TrustedRootKey> keys) => Keys = keys;

    public IReadOnlyList<TrustedRootKey> Keys { get; }

    public bool HasKeys => Keys.Count > 0;

    /// <summary>Lower-case hex SHA-256 of the raw public key bytes.</summary>
    public static string Fingerprint(byte[] publicKey)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        return Convert.ToHexStringLower(SHA256.HashData(publicKey));
    }

    /// <summary>Verifier for <see cref="VehicleDataService.ApplyPackage"/>. Check <see cref="HasKeys"/> first.</summary>
    public DefinitionPackageVerifier CreateVerifier(bool allowSampleData = false)
    {
        if (!HasKeys)
            throw new InvalidOperationException("No trusted root keys are provisioned: update packages are refused.");
        return new DefinitionPackageVerifier(Keys.Select(k => k.PublicKey).ToList(), allowSampleData);
    }

    public static TrustedRootKeys LoadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            throw new VehicleDefinitionFormatException("TRUST_NOT_FOUND", "The trusted root key file was not found.");

        byte[] bytes;
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes)
                throw new VehicleDefinitionFormatException("TRUST_TOO_LARGE", "The trusted root key file is too large.");
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is not VehicleDefinitionFormatException
                                   && (ex is IOException or UnauthorizedAccessException))
        {
            throw new VehicleDefinitionFormatException(
                "TRUST_UNREADABLE", "The trusted root key file could not be read: " + ex.Message, inner: ex);
        }

        return Parse(bytes);
    }

    public static TrustedRootKeys Parse(byte[] json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > MaxFileBytes)
            throw new VehicleDefinitionFormatException("TRUST_TOO_LARGE", "The trusted root key file is too large.");

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new VehicleDefinitionFormatException("TRUST_NOT_JSON", "The trusted root key file is not valid JSON.", inner: ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw Invalid("The file must be a JSON object.");
            if (ContainsPrivateMaterial(root))
                throw Invalid("The file contains private key material. Remove it and treat that key as compromised.");

            if (!root.TryGetProperty("format_version", out var fv) || fv.ValueKind != JsonValueKind.Number
                || !fv.TryGetInt32(out var version))
                throw Invalid("format_version is missing.");
            if (version != 1)
                throw new VehicleDefinitionFormatException("TRUST_FORMAT_UNSUPPORTED", "format_version " + version + " is not supported.");

            if (!root.TryGetProperty("keys", out var array) || array.ValueKind != JsonValueKind.Array)
                throw Invalid("keys must be an array.");

            var keys = new List<TrustedRootKey>();
            foreach (var item in array.EnumerateArray())
            {
                var id = Text(item, "id");
                if (id is null || !IdPattern.IsMatch(id))
                    throw Invalid("A key has a missing or invalid id.");

                var role = Text(item, "role");
                if (role is not ("active" or "backup"))
                    throw Invalid("Key " + id + ": role must be active or backup.");

                var encoded = Text(item, "public_key");
                var buffer = new byte[Ed25519Verifier.PublicKeySize];
                if (encoded is null || !Convert.TryFromBase64String(encoded.Trim(), buffer, out var written)
                    || written != buffer.Length)
                    throw Invalid("Key " + id + ": public_key must be base64 of exactly 32 bytes.");

                var fingerprint = Fingerprint(buffer);
                var declared = Text(item, "fingerprint_sha256");
                if (declared is null || !string.Equals(declared.Trim(), fingerprint, StringComparison.OrdinalIgnoreCase))
                    throw Invalid("Key " + id + ": fingerprint_sha256 does not match public_key (copy/paste error?).");

                if (keys.Any(k => k.Id == id || k.FingerprintSha256 == fingerprint))
                    throw Invalid("Key " + id + ": duplicate id or key.");

                keys.Add(new TrustedRootKey(id, role, buffer, fingerprint));
            }

            if (keys.Count > 0 && keys.Count(k => k.Role == "active") != 1)
                throw Invalid("Exactly one key must have role active.");

            return new TrustedRootKeys(keys);
        }
    }

    private static string? Text(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String
            ? e.GetString()
            : null;

    private static VehicleDefinitionFormatException Invalid(string message) => new("TRUST_INVALID", message);

    private static bool ContainsPrivateMaterial(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name.Contains("private", StringComparison.OrdinalIgnoreCase)
                        || property.Name.Contains("secret", StringComparison.OrdinalIgnoreCase)
                        || ContainsPrivateMaterial(property.Value))
                        return true;
                }

                return false;
            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    if (ContainsPrivateMaterial(child))
                        return true;
                }

                return false;
            case JsonValueKind.String:
                return (element.GetString() ?? string.Empty).Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase);
            default:
                return false;
        }
    }
}
