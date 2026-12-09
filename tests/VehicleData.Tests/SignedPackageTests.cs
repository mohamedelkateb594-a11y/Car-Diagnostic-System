using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;
using VehicleData;

namespace VehicleData.Tests;

/// <summary>
/// Signed package tests. Keys are generated per test run and exist only in memory; the payloads are invented.
/// </summary>
public sealed class SignedPackageTests : IDisposable
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-09T00:00:00Z");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vd-signed-" + Guid.NewGuid().ToString("N"));

    private readonly (Ed25519PrivateKeyParameters Priv, byte[] Pub) _root = NewKey();
    private readonly (Ed25519PrivateKeyParameters Priv, byte[] Pub) _release = NewKey();

    public SignedPackageTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static (Ed25519PrivateKeyParameters Priv, byte[] Pub) NewKey()
    {
        var gen = new Ed25519KeyPairGenerator();
        gen.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        var pair = gen.GenerateKeyPair();
        return ((Ed25519PrivateKeyParameters)pair.Private, ((Ed25519PublicKeyParameters)pair.Public).GetEncoded());
    }

    private static string SignB64(Ed25519PrivateKeyParameters key, string domain, byte[] data)
    {
        var msg = Encoding.UTF8.GetBytes(domain).Concat(data).ToArray();
        var signer = new Ed25519Signer();
        signer.Init(true, key);
        signer.BlockUpdate(msg, 0, msg.Length);
        return Convert.ToBase64String(signer.GenerateSignature());
    }

    private sealed record Opts(
        int PackageVersion = 1,
        int DataVersion = 1,
        int? PayloadDataVersion = null,
        string CreatedAt = "2026-06-01T00:00:00Z",
        string? ExpiresAt = null,
        string KeyId = "rel-1",
        string PayloadFile = "vehicle-definitions.json",
        int KeysetVersion = 1,
        string NotBefore = "2026-01-01T00:00:00Z",
        string NotAfter = "2027-01-01T00:00:00Z",
        bool Revoke = false,
        string Verification = "standard");

    private static byte[] Payload(int dataVersion, string verification) =>
        Encoding.UTF8.GetBytes(
            "{ \"meta\": {\"format_version\": 1, \"data_version\": " + dataVersion + "}, "
            + "\"sources\": [ {\"key\": \"s1\", \"name\": \"invented test source\", \"license\": \"test-only\", "
            + "\"verification\": \"" + verification + "\"} ] }");

    private SignedPackageContent Build(Opts? options = null)
    {
        var o = options ?? new Opts();
        var payload = Payload(o.PayloadDataVersion ?? o.DataVersion, o.Verification);
        var sha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var expires = o.ExpiresAt is null ? "null" : "\"" + o.ExpiresAt + "\"";

        var manifest = Encoding.UTF8.GetBytes(
            "{\"format\":1,\"package_version\":" + o.PackageVersion + ",\"data_version\":" + o.DataVersion
            + ",\"created_at\":\"" + o.CreatedAt + "\",\"expires_at\":" + expires
            + ",\"min_app_format\":1,\"payload_file\":\"" + o.PayloadFile + "\",\"payload_sha256\":\"" + sha
            + "\",\"payload_size\":" + payload.Length + ",\"key_id\":\"" + o.KeyId + "\"}");

        var revoked = o.Revoke ? "{\"key_id\":\"rel-1\"}" : string.Empty;
        var keyset = Encoding.UTF8.GetBytes(
            "{\"keyset_version\":" + o.KeysetVersion + ",\"issued_at\":\"2026-01-01T00:00:00Z\",\"keys\":["
            + "{\"key_id\":\"rel-1\",\"public_key\":\"" + Convert.ToBase64String(_release.Pub)
            + "\",\"not_before\":\"" + o.NotBefore + "\",\"not_after\":\"" + o.NotAfter + "\"}],\"revoked\":["
            + revoked + "]}");

        return new SignedPackageContent(
            manifest, SignB64(_release.Priv, DefinitionPackageVerifier.ManifestDomain, manifest),
            payload, keyset, SignB64(_root.Priv, DefinitionPackageVerifier.KeysetDomain, keyset));
    }

    private DefinitionPackageVerifier Verifier(bool allowSample = false) =>
        new(new[] { _root.Pub }, allowSample);

    private static readonly PackageTrustState Fresh = new(0, 0);

    [Fact]
    public void Rfc8032_test_vector_1_verifies_and_rejects_changes()
    {
        var pub = Convert.FromHexString("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");
        var sig = Convert.FromHexString(
            "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b");

        Assert.True(Ed25519Verifier.Verify(pub, ReadOnlySpan<byte>.Empty, sig));
        Assert.False(Ed25519Verifier.Verify(pub, new byte[] { 1 }, sig));

        var flipped = (byte[])sig.Clone();
        flipped[10] ^= 0x01;
        Assert.False(Ed25519Verifier.Verify(pub, ReadOnlySpan<byte>.Empty, flipped));
        Assert.False(Ed25519Verifier.Verify(new byte[5], ReadOnlySpan<byte>.Empty, sig));
        Assert.False(Ed25519Verifier.Verify(pub, ReadOnlySpan<byte>.Empty, new byte[10]));
    }

    [Fact]
    public void Valid_package_is_accepted()
    {
        var r = Verifier().Verify(Build(), Fresh, Now);

        Assert.True(r.Ok);
        Assert.Equal("PACKAGE_VERIFIED", r.Code);
        Assert.Equal(1, r.Package!.PackageVersion);
        Assert.Equal("rel-1", r.Package.KeyId);
    }

    [Fact]
    public void Tampered_payload_is_rejected()
    {
        var p = Build();
        var payload = (byte[])p.Payload.Clone();
        payload[payload.Length - 5] ^= 0x01;

        var r = Verifier().Verify(p with { Payload = payload }, Fresh, Now);

        Assert.Equal("PAYLOAD_HASH_MISMATCH", r.Code);
    }

    [Fact]
    public void Tampered_manifest_is_rejected()
    {
        var p = Build();
        var text = Encoding.UTF8.GetString(p.Manifest).Replace("\"package_version\":1", "\"package_version\":9");

        var r = Verifier().Verify(p with { Manifest = Encoding.UTF8.GetBytes(text) }, Fresh, Now);

        Assert.Equal("MANIFEST_SIGNATURE_INVALID", r.Code);
    }

    [Fact]
    public void Manifest_signed_with_another_key_is_rejected()
    {
        var p = Build();
        var other = NewKey();

        var r = Verifier().Verify(
            p with { ManifestSignature = SignB64(other.Priv, DefinitionPackageVerifier.ManifestDomain, p.Manifest) },
            Fresh, Now);

        Assert.Equal("MANIFEST_SIGNATURE_INVALID", r.Code);
    }

    [Fact]
    public void Signature_with_wrong_domain_prefix_is_rejected()
    {
        var p = Build();

        var r = Verifier().Verify(
            p with { ManifestSignature = SignB64(_release.Priv, DefinitionPackageVerifier.KeysetDomain, p.Manifest) },
            Fresh, Now);

        Assert.Equal("MANIFEST_SIGNATURE_INVALID", r.Code);
    }

    [Fact]
    public void Keyset_not_signed_by_a_root_key_is_rejected()
    {
        var p = Build();
        var other = NewKey();

        var r = Verifier().Verify(
            p with { KeysetSignature = SignB64(other.Priv, DefinitionPackageVerifier.KeysetDomain, p.Keyset) },
            Fresh, Now);

        Assert.Equal("KEYSET_SIGNATURE_INVALID", r.Code);
    }

    [Fact]
    public void Unknown_and_revoked_keys_are_rejected()
    {
        Assert.Equal("KEY_UNKNOWN", Verifier().Verify(Build(new Opts(KeyId: "rel-9")), Fresh, Now).Code);
        Assert.Equal("KEY_REVOKED", Verifier().Verify(Build(new Opts(Revoke: true)), Fresh, Now).Code);
    }

    [Fact]
    public void Package_created_outside_the_key_window_is_rejected()
    {
        var r = Verifier().Verify(Build(new Opts(CreatedAt: "2028-01-01T00:00:00Z")), Fresh, Now);

        Assert.Equal("KEY_NOT_VALID_AT_CREATION", r.Code);
    }

    [Fact]
    public void Old_or_equal_package_version_and_old_keyset_are_rejected()
    {
        Assert.Equal("PACKAGE_ROLLBACK", Verifier().Verify(Build(), new PackageTrustState(1, 1), Now).Code);
        Assert.Equal("PACKAGE_ROLLBACK",
            Verifier().Verify(Build(new Opts(PackageVersion: 3)), new PackageTrustState(4, 1), Now).Code);
        Assert.Equal("KEYSET_ROLLBACK", Verifier().Verify(Build(), new PackageTrustState(0, 5), Now).Code);
        Assert.True(Verifier().Verify(Build(new Opts(PackageVersion: 2)), new PackageTrustState(1, 1), Now).Ok);
    }

    [Fact]
    public void Expired_package_is_rejected()
    {
        var r = Verifier().Verify(Build(new Opts(ExpiresAt: "2026-07-01T00:00:00Z")), Fresh, Now);

        Assert.Equal("PACKAGE_EXPIRED", r.Code);
    }

    [Fact]
    public void Payload_file_with_a_path_is_rejected()
    {
        var r = Verifier().Verify(Build(new Opts(PayloadFile: "../vehicle-definitions.json")), Fresh, Now);

        Assert.Equal("MANIFEST_INVALID", r.Code);
    }

    [Fact]
    public void Data_version_must_match_the_signed_manifest()
    {
        var r = Verifier().Verify(Build(new Opts(DataVersion: 2, PayloadDataVersion: 1)), Fresh, Now);

        Assert.Equal("PACKAGE_DATA_VERSION_MISMATCH", r.Code);
    }

    [Fact]
    public void Sample_data_is_rejected_unless_explicitly_allowed()
    {
        var p = Build(new Opts(Verification: "sample_unverified"));

        Assert.Equal("PACKAGE_SAMPLE_DATA", Verifier().Verify(p, Fresh, Now).Code);
        Assert.True(Verifier(allowSample: true).Verify(p, Fresh, Now).Ok);
    }

    [Fact]
    public void Oversized_or_empty_files_are_rejected()
    {
        var p = Build();

        Assert.Equal("PACKAGE_SIZE_INVALID",
            Verifier().Verify(p with { Manifest = new byte[DefinitionPackageVerifier.MaxMetaBytes + 1] }, Fresh, Now).Code);
        Assert.Equal("PACKAGE_SIZE_INVALID", Verifier().Verify(p with { Payload = Array.Empty<byte>() }, Fresh, Now).Code);
    }

    [Fact]
    public void Malformed_signature_text_is_rejected_without_throwing()
    {
        var p = Build();

        Assert.Equal("MANIFEST_SIGNATURE_INVALID", Verifier().Verify(p with { ManifestSignature = "not base64!" }, Fresh, Now).Code);
        Assert.Equal("KEYSET_SIGNATURE_INVALID", Verifier().Verify(p with { KeysetSignature = "" }, Fresh, Now).Code);
    }

    private string WritePackage(SignedPackageContent p, string name)
    {
        var dir = Path.Combine(_dir, name);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "vehicle-definitions.json"), p.Payload);
        File.WriteAllBytes(Path.Combine(dir, "manifest.json"), p.Manifest);
        File.WriteAllText(Path.Combine(dir, "manifest.sig"), p.ManifestSignature);
        File.WriteAllBytes(Path.Combine(dir, "keyset.json"), p.Keyset);
        File.WriteAllText(Path.Combine(dir, "keyset.sig"), p.KeysetSignature);
        return dir;
    }

    [Fact]
    public void Installer_installs_a_signed_package_and_blocks_replay()
    {
        var target = Path.Combine(_dir, "app", "vehicle-definitions.json");
        var state = Path.Combine(_dir, "app", "package-state.json");
        var audit = Path.Combine(_dir, "app", "audit.log");
        var pkg = WritePackage(Build(new Opts(PackageVersion: 1, DataVersion: 1)), "pkg1");

        var r1 = SignedPackageInstaller.Install(pkg, target, state, audit, Verifier(), Now);

        Assert.Equal(DefinitionUpdateOutcome.Installed, r1.Outcome);
        Assert.Equal(1, VehicleDefinitionLoader.LoadFile(target).DataVersion);
        Assert.Equal(new PackageTrustState(1, 1), new PackageTrustStateStore(state).Load());

        var before = File.ReadAllBytes(target);
        var r2 = SignedPackageInstaller.Install(pkg, target, state, audit, Verifier(), Now);

        Assert.Equal(DefinitionUpdateOutcome.Rejected, r2.Outcome);
        Assert.Equal("PACKAGE_ROLLBACK", r2.Code);
        Assert.Equal(before, File.ReadAllBytes(target));
        Assert.Equal(2, File.ReadAllLines(audit).Length);

        var pkg2 = WritePackage(Build(new Opts(PackageVersion: 2, DataVersion: 2)), "pkg2");
        var r3 = SignedPackageInstaller.Install(pkg2, target, state, audit, Verifier(), Now);

        Assert.Equal(DefinitionUpdateOutcome.Installed, r3.Outcome);
        Assert.Equal(2, VehicleDefinitionLoader.LoadFile(target).DataVersion);
        Assert.Equal(2, new PackageTrustStateStore(state).Load().HighestPackageVersion);
    }

    [Fact]
    public void Installer_leaves_the_target_untouched_when_verification_fails()
    {
        var target = Path.Combine(_dir, "vehicle-definitions.json");
        File.WriteAllBytes(target, Payload(1, "standard"));
        var before = File.ReadAllBytes(target);
        var state = Path.Combine(_dir, "package-state.json");

        var p = Build(new Opts(PackageVersion: 1, DataVersion: 2));
        var payload = (byte[])p.Payload.Clone();
        payload[payload.Length - 5] ^= 0x01;
        var pkg = WritePackage(p with { Payload = payload }, "tampered");

        var r = SignedPackageInstaller.Install(pkg, target, state, Path.Combine(_dir, "audit.log"), Verifier(), Now);

        Assert.Equal("PAYLOAD_HASH_MISMATCH", r.Code);
        Assert.Equal(before, File.ReadAllBytes(target));
        Assert.False(File.Exists(state));
    }

    [Fact]
    public void Installer_reports_missing_files_and_an_unreadable_state_file()
    {
        var target = Path.Combine(_dir, "vehicle-definitions.json");
        var empty = Path.Combine(_dir, "empty");
        Directory.CreateDirectory(empty);

        var r1 = SignedPackageInstaller.Install(
            empty, target, Path.Combine(_dir, "s1.json"), Path.Combine(_dir, "a.log"), Verifier(), Now);
        Assert.Equal("PACKAGE_FILE_MISSING", r1.Code);

        var badState = Path.Combine(_dir, "s2.json");
        File.WriteAllText(badState, "garbage");
        var pkg = WritePackage(Build(), "pkg");
        var r2 = SignedPackageInstaller.Install(pkg, target, badState, Path.Combine(_dir, "a.log"), Verifier(), Now);
        Assert.Equal("PACKAGE_STATE_UNREADABLE", r2.Code);
        Assert.False(File.Exists(target));
    }
}
