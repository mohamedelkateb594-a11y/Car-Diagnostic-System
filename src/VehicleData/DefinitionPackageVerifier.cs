using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VehicleData;

/// <summary>Highest versions accepted so far (anti-rollback). Stored by <see cref="PackageTrustStateStore"/>.</summary>
public sealed record PackageTrustState(int HighestPackageVersion, int HighestKeysetVersion);

/// <summary>The files of one package, already read into memory. Signatures are base64 text (64 raw bytes).</summary>
public sealed record SignedPackageContent(
    byte[] Manifest, string ManifestSignature, byte[] Payload, byte[] Keyset, string KeysetSignature);

public sealed record VerifiedPackage(
    byte[] Payload, int PackageVersion, int DataVersion, int KeysetVersion, string KeyId, string PayloadSha256);

/// <summary>Success has Code PACKAGE_VERIFIED and a non-null <see cref="Package"/>; failures have a specific code.</summary>
public sealed record PackageVerificationResult(string Code, string Message, VerifiedPackage? Package)
{
    public bool Ok => Package is not null;
}

/// <summary>
/// Verifies a definition update package in memory, following docs/vehicle-data/PACKAGE_SIGNING_DESIGN.md section 4.
/// Nothing is written here. Codes: PACKAGE_SIZE_INVALID, KEYSET_SIGNATURE_INVALID, KEYSET_INVALID, KEYSET_ROLLBACK,
/// MANIFEST_INVALID, KEY_UNKNOWN, KEY_REVOKED, MANIFEST_SIGNATURE_INVALID, MANIFEST_FORMAT_UNSUPPORTED,
/// MANIFEST_APP_TOO_OLD, KEY_NOT_VALID_AT_CREATION, PAYLOAD_HASH_MISMATCH, PACKAGE_ROLLBACK, PACKAGE_EXPIRED,
/// PACKAGE_DATA_VERSION_MISMATCH, PACKAGE_SAMPLE_DATA, or a DEFS_* code from the payload loader.
///
/// Temporary decisions (design says "ignore a lower keyset and keep the stored one"): the stored keyset is not
/// persisted yet, so a package whose keyset_version is lower than the highest accepted is rejected instead of
/// falling back (KEYSET_ROLLBACK). Unsigned packages are never accepted; there is no developer mode.
/// </summary>
public sealed class DefinitionPackageVerifier
{
    public const string ManifestDomain = "CDS-VDEF-MANIFEST-v1\n";
    public const string KeysetDomain = "CDS-VDEF-KEYSET-v1\n";
    public const string ExpectedPayloadFile = "vehicle-definitions.json";
    public const int AppFormat = 1;
    public const int MaxMetaBytes = 64 * 1024;

    private readonly IReadOnlyList<byte[]> _rootKeys;

    /// <param name="rootPublicKeys">Embedded root public keys (32 bytes each): the active one and the backup.</param>
    /// <param name="allowSampleData">Accept payloads containing sample_unverified sources (tests/dev only).</param>
    public DefinitionPackageVerifier(IEnumerable<byte[]> rootPublicKeys, bool allowSampleData = false)
    {
        ArgumentNullException.ThrowIfNull(rootPublicKeys);
        var keys = rootPublicKeys.ToList();
        if (keys.Count == 0 || keys.Any(k => k is null || k.Length != Ed25519Verifier.PublicKeySize))
            throw new ArgumentException("At least one 32-byte root public key is required.", nameof(rootPublicKeys));
        _rootKeys = keys;
        AllowSampleData = allowSampleData;
    }

    public bool AllowSampleData { get; }

    public PackageVerificationResult Verify(SignedPackageContent package, PackageTrustState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(state);

        // 1. size limits
        if (package.Manifest.Length == 0 || package.Manifest.Length > MaxMetaBytes
            || package.Keyset.Length == 0 || package.Keyset.Length > MaxMetaBytes
            || package.Payload.Length == 0 || package.Payload.Length > VehicleDefinitionLoader.MaxFileBytes)
            return Fail("PACKAGE_SIZE_INVALID", "A package file is empty or larger than the allowed size.");

        // 2. keyset signed by a root key
        if (!TryDecode(package.KeysetSignature, Ed25519Verifier.SignatureSize, out var keysetSig)
            || !VerifiedByAnyRoot(WithDomain(KeysetDomain, package.Keyset), keysetSig))
            return Fail("KEYSET_SIGNATURE_INVALID", "The key set is not signed by a trusted root key.");

        if (!TryParseKeyset(package.Keyset, out var keyset))
            return Fail("KEYSET_INVALID", "The key set content is malformed.");
        if (keyset.Version < state.HighestKeysetVersion)
            return Fail("KEYSET_ROLLBACK", "The key set is older than one already accepted.");

        // 3/4/5. manifest: find the key, check the signature BEFORE trusting any other manifest field
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(package.Manifest);
        }
        catch (JsonException)
        {
            return Fail("MANIFEST_INVALID", "The manifest is not valid JSON.");
        }

        using (doc)
        {
            var m = doc.RootElement;
            if (!TryString(m, "key_id", out var keyId))
                return Fail("MANIFEST_INVALID", "The manifest has no key_id.");

            var key = keyset.Keys.FirstOrDefault(k => string.Equals(k.KeyId, keyId, StringComparison.Ordinal));
            if (key is null)
                return Fail("KEY_UNKNOWN", "The signing key is not in the key set.");
            if (keyset.Revoked.Contains(keyId))
                return Fail("KEY_REVOKED", "The signing key has been revoked.");

            if (!TryDecode(package.ManifestSignature, Ed25519Verifier.SignatureSize, out var manifestSig)
                || !Ed25519Verifier.Verify(key.PublicKey, WithDomain(ManifestDomain, package.Manifest), manifestSig))
                return Fail("MANIFEST_SIGNATURE_INVALID", "The manifest signature is not valid.");

            // manifest fields (now authenticated)
            if (!TryInt(m, "format", out var format) || !TryInt(m, "min_app_format", out var minApp)
                || !TryInt(m, "package_version", out var packageVersion) || !TryInt(m, "data_version", out var dataVersion)
                || !TryInt(m, "payload_size", out var payloadSize)
                || !TryString(m, "payload_file", out var payloadFile) || !TryString(m, "payload_sha256", out var sha)
                || !TryDate(m, "created_at", out var createdAt))
                return Fail("MANIFEST_INVALID", "The manifest is missing a required field.");

            DateTimeOffset? expiresAt = null;
            if (m.TryGetProperty("expires_at", out var exp) && exp.ValueKind != JsonValueKind.Null)
            {
                if (!TryDate(m, "expires_at", out var parsedExpiry))
                    return Fail("MANIFEST_INVALID", "The manifest expires_at is not a valid date.");
                expiresAt = parsedExpiry;
            }

            if (format != 1)
                return Fail("MANIFEST_FORMAT_UNSUPPORTED", "The manifest format is not supported.");
            if (minApp > AppFormat)
                return Fail("MANIFEST_APP_TOO_OLD", "This package needs a newer application format.");
            if (!string.Equals(payloadFile, ExpectedPayloadFile, StringComparison.Ordinal))
                return Fail("MANIFEST_INVALID", "The manifest payload_file is not the expected file name.");

            // 4b. key validity window at package creation
            if (createdAt < key.NotBefore || createdAt > key.NotAfter)
                return Fail("KEY_NOT_VALID_AT_CREATION", "The signing key was not valid when the package was created.");

            // 6. payload size and hash
            if (package.Payload.Length != payloadSize || !HashMatches(package.Payload, sha))
                return Fail("PAYLOAD_HASH_MISMATCH", "The payload does not match the signed size and hash.");

            // 7. anti-rollback and expiry
            if (packageVersion <= state.HighestPackageVersion)
                return Fail("PACKAGE_ROLLBACK", "The package version is not newer than one already accepted.");
            if (expiresAt is not null && expiresAt <= now)
                return Fail("PACKAGE_EXPIRED", "The package has expired.");

            // 8. payload structure
            VehicleDefinitionSet defs;
            try
            {
                defs = VehicleDefinitionLoader.Parse(package.Payload);
            }
            catch (VehicleDefinitionFormatException ex)
            {
                return Fail(ex.Code, ex.Message);
            }

            if (defs.DataVersion != dataVersion)
                return Fail("PACKAGE_DATA_VERSION_MISMATCH", "The payload data_version differs from the signed manifest.");
            if (defs.ContainsSampleData && !AllowSampleData)
                return Fail("PACKAGE_SAMPLE_DATA", "The payload contains sample_unverified data.");

            return new PackageVerificationResult("PACKAGE_VERIFIED", "Package verified.",
                new VerifiedPackage(package.Payload, packageVersion, dataVersion, keyset.Version, keyId,
                    sha.ToLowerInvariant()));
        }
    }

    private bool VerifiedByAnyRoot(byte[] message, byte[] signature)
    {
        foreach (var root in _rootKeys)
        {
            if (Ed25519Verifier.Verify(root, message, signature))
                return true;
        }

        return false;
    }

    private static PackageVerificationResult Fail(string code, string message) => new(code, message, null);

    private static byte[] WithDomain(string domain, byte[] data)
    {
        var prefix = Encoding.UTF8.GetBytes(domain);
        var all = new byte[prefix.Length + data.Length];
        Buffer.BlockCopy(prefix, 0, all, 0, prefix.Length);
        Buffer.BlockCopy(data, 0, all, prefix.Length, data.Length);
        return all;
    }

    private static bool HashMatches(byte[] payload, string expectedHex)
    {
        if (expectedHex.Length != 64)
            return false;
        byte[] expected;
        try
        {
            expected = Convert.FromHexString(expectedHex);
        }
        catch (FormatException)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(payload), expected);
    }

    private static bool TryDecode(string? base64, int expectedLength, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(base64))
            return false;
        var buffer = new byte[expectedLength];
        if (!Convert.TryFromBase64String(base64.Trim(), buffer, out var written) || written != expectedLength)
            return false;
        bytes = buffer;
        return true;
    }

    private sealed record KeysetKey(string KeyId, byte[] PublicKey, DateTimeOffset NotBefore, DateTimeOffset NotAfter);

    private sealed record Keyset(int Version, List<KeysetKey> Keys, HashSet<string> Revoked);

    private static bool TryParseKeyset(byte[] bytes, out Keyset keyset)
    {
        keyset = new Keyset(0, new List<KeysetKey>(), new HashSet<string>(StringComparer.Ordinal));
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            if (!TryInt(root, "keyset_version", out var version) || version < 1)
                return false;
            if (!root.TryGetProperty("keys", out var keys) || keys.ValueKind != JsonValueKind.Array)
                return false;

            var list = new List<KeysetKey>();
            foreach (var k in keys.EnumerateArray())
            {
                if (!TryString(k, "key_id", out var id) || !TryString(k, "public_key", out var pub)
                    || !TryDate(k, "not_before", out var from) || !TryDate(k, "not_after", out var to)
                    || !TryDecode(pub, Ed25519Verifier.PublicKeySize, out var pubBytes))
                    return false;
                if (list.Any(x => string.Equals(x.KeyId, id, StringComparison.Ordinal)))
                    return false;
                list.Add(new KeysetKey(id, pubBytes, from, to));
            }

            var revoked = new HashSet<string>(StringComparer.Ordinal);
            if (root.TryGetProperty("revoked", out var rev))
            {
                if (rev.ValueKind != JsonValueKind.Array)
                    return false;
                foreach (var r in rev.EnumerateArray())
                {
                    if (!TryString(r, "key_id", out var rid))
                        return false;
                    revoked.Add(rid);
                }
            }

            keyset = new Keyset(version, list, revoked);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryString(JsonElement obj, string name, out string value)
    {
        value = string.Empty;
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var e)
            && e.ValueKind == JsonValueKind.String)
        {
            value = e.GetString() ?? string.Empty;
            return value.Length > 0;
        }

        return false;
    }

    private static bool TryInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        return obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var e)
            && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out value);
    }

    private static bool TryDate(JsonElement obj, string name, out DateTimeOffset value)
    {
        value = default;
        return TryString(obj, name, out var text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out value);
    }
}
