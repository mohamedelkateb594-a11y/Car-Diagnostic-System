using System.Security.Cryptography;
using System.Text;
using VehicleData;

namespace VehicleData.Tests;

public sealed class TrustedRootKeysTests
{
    private static byte[] NewKey() => RandomNumberGenerator.GetBytes(32);

    private static string KeyJson(string id, string role, byte[] key, string? fingerprint = null) =>
        "{\"id\":\"" + id + "\",\"role\":\"" + role + "\",\"public_key\":\"" + Convert.ToBase64String(key)
        + "\",\"fingerprint_sha256\":\"" + (fingerprint ?? TrustedRootKeys.Fingerprint(key)) + "\"}";

    private static byte[] Doc(params string[] keys) =>
        Encoding.UTF8.GetBytes("{\"format_version\":1,\"keys\":[" + string.Join(",", keys) + "]}");

    private static void AssertInvalid(byte[] doc, string code = "TRUST_INVALID")
    {
        var ex = Assert.Throws<VehicleDefinitionFormatException>(() => TrustedRootKeys.Parse(doc));
        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public void Active_and_backup_keys_are_parsed_and_build_a_verifier()
    {
        var active = NewKey();
        var backup = NewKey();

        var keys = TrustedRootKeys.Parse(Doc(KeyJson("root-2026", "active", active), KeyJson("root-backup", "backup", backup)));

        Assert.True(keys.HasKeys);
        Assert.Equal(2, keys.Keys.Count);
        Assert.Equal(TrustedRootKeys.Fingerprint(active), keys.Keys[0].FingerprintSha256);
        Assert.NotNull(keys.CreateVerifier());
    }

    [Fact]
    public void No_keys_is_allowed_but_refuses_every_update()
    {
        var keys = TrustedRootKeys.Parse(Doc());

        Assert.False(keys.HasKeys);
        Assert.Throws<InvalidOperationException>(() => keys.CreateVerifier());
    }

    [Fact]
    public void A_mismatched_fingerprint_is_rejected()
    {
        var key = NewKey();
        AssertInvalid(Doc(KeyJson("root-2026", "active", key, new string('0', 64))));
    }

    [Fact]
    public void A_key_that_is_not_32_bytes_is_rejected()
    {
        AssertInvalid(Doc(KeyJson("root-2026", "active", RandomNumberGenerator.GetBytes(31))));
    }

    [Fact]
    public void Role_id_and_duplicate_rules_are_enforced()
    {
        var a = NewKey();
        var b = NewKey();

        AssertInvalid(Doc(KeyJson("r1", "active", a), KeyJson("r2", "active", b)));
        AssertInvalid(Doc(KeyJson("r1", "backup", a)));
        AssertInvalid(Doc(KeyJson("r1", "admin", a)));
        AssertInvalid(Doc(KeyJson("bad id!", "active", a)));
        AssertInvalid(Doc(KeyJson("r1", "active", a), KeyJson("r1", "backup", b)));
        AssertInvalid(Doc(KeyJson("r1", "active", a), KeyJson("r2", "backup", a)));
    }

    [Fact]
    public void Private_key_material_is_rejected_by_name_and_by_content()
    {
        AssertInvalid(Encoding.UTF8.GetBytes("{\"format_version\":1,\"private_key\":\"x\",\"keys\":[]}"));

        var pem = "-----BEGIN " + "PRIVATE KEY" + "-----";
        AssertInvalid(Encoding.UTF8.GetBytes("{\"format_version\":1,\"note\":\"" + pem + "\",\"keys\":[]}"));
    }

    [Fact]
    public void Bad_json_format_and_size_have_their_own_codes()
    {
        AssertInvalid(Encoding.UTF8.GetBytes("not json"), "TRUST_NOT_JSON");
        AssertInvalid(Encoding.UTF8.GetBytes("{\"format_version\":2,\"keys\":[]}"), "TRUST_FORMAT_UNSUPPORTED");
        AssertInvalid(new byte[TrustedRootKeys.MaxFileBytes + 1], "TRUST_TOO_LARGE");
    }

    [Fact]
    public void Missing_file_is_reported()
    {
        var ex = Assert.Throws<VehicleDefinitionFormatException>(
            () => TrustedRootKeys.LoadFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json")));
        Assert.Equal("TRUST_NOT_FOUND", ex.Code);
    }

    [Fact]
    public void The_shipped_file_is_valid_and_holds_public_keys_only()
    {
        var keys = TrustedRootKeys.LoadFile(RepoFiles.Find("data", "trust", "root-public-keys.json"));

        Assert.All(keys.Keys, k => Assert.Equal(32, k.PublicKey.Length));
    }
}
