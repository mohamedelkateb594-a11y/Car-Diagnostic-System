using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;
using VehicleData;
using VehicleData.Import;

namespace VehicleData.Tests;

/// <summary>Import tests. All vehicles are invented; signing keys exist only in memory.</summary>
public sealed class VehicleImportTests : IDisposable
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-09T00:00:00Z");
    private static readonly CancellationToken Ct = CancellationToken.None;

    private const string Seed = """
        {"meta":{"format_version":1,"data_version":1},
         "sources":[{"key":"s","name":"test","license":"test-only","verification":"standard"}],
         "generic_ecus":[{"name":"Generic","protocol":"OBD-II","source":"s"}],
         "manufacturers":[{"name":"SeedMake","source":"s","models":[{"name":"One","source":"s",
           "variants":[{"year_from":2010,"year_to":2012,"engine_code":"A1","source":"s"}]}]}]}
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vd-import-" + Guid.NewGuid().ToString("N"));
    private readonly (Ed25519PrivateKeyParameters Priv, byte[] Pub) _root = NewKey();
    private readonly (Ed25519PrivateKeyParameters Priv, byte[] Pub) _release = NewKey();
    private readonly VehicleDataService _data;
    private readonly VehicleImportService _service;

    public VehicleImportTests()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "vehicle-definitions.json");
        File.WriteAllText(path, Seed);
        _data = new VehicleDataService(path);
        _data.Load();
        _service = new VehicleImportService(
            _data, () => new DefinitionPackageVerifier(new[] { _root.Pub }, false), () => Now);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private byte[] Active() => File.ReadAllBytes(_data.DefinitionFilePath);

    private ImportPlan Plan(string name, byte[] bytes, ImportPolicy policy = ImportPolicy.AbortOnConflict) =>
        _service.Plan(UserFileReader.Read(Write(name, bytes)), policy);

    private async Task<int> CountAsync() => (await _data.Reader!.SearchAsync(null, null, null, null, Ct)).Count;

    private static byte[] Vehicle(string make, string model, int yearTo, string engine) => Encoding.UTF8.GetBytes(
        "{\"sources\":[{\"key\":\"u\",\"name\":\"mine\",\"license\":\"own\",\"verification\":\"sample_unverified\"}],"
        + "\"manufacturers\":[{\"name\":\"" + make + "\",\"source\":\"u\",\"models\":[{\"name\":\"" + model
        + "\",\"source\":\"u\",\"variants\":[{\"year_from\":2010,\"year_to\":" + yearTo
        + ",\"engine_code\":\"" + engine + "\",\"source\":\"u\"}]}]}]}");

    [Theory]
    [InlineData("t.json", ImportFormat.Json)]
    [InlineData("t.xlsx", ImportFormat.Xlsx)]
    [InlineData("t.zip", ImportFormat.CsvZip)]
    public async Task Template_of_each_format_imports_unverified_and_without_ecus(string name, ImportFormat format)
    {
        var bytes = format switch
        {
            ImportFormat.Json => ImportTemplates.Json(),
            ImportFormat.Xlsx => ImportTemplates.Xlsx(),
            _ => ImportTemplates.CsvZip(),
        };
        var before = Active();
        var plan = Plan(name, bytes);
        Assert.Equal(format, plan.Document.Format);
        Assert.Equal(2, plan.Count(ImportAction.Add));
        Assert.Equal(before, Active()); // preview writes nothing

        var result = _service.Apply(plan);

        Assert.True(result.Success, result.Code + " " + result.Message);
        var found = Assert.Single(await _data.Reader!.SearchAsync("ExampleMake", null, null, null, Ct));
        Assert.Equal(VerificationLevel.SampleUnverified, found.Verification);
        Assert.StartsWith("user-import:", found.SourceId);
        Assert.Empty(await _data.Reader!.GetEcusAsync(found.DefinitionId, Ct));

        var again = Plan(name, bytes);
        Assert.False(again.CanApply);
        Assert.Equal(2, again.Count(ImportAction.Duplicate));
    }

    [Theory]
    [InlineData("bad.json", "{ not json", "IMPORT_MALFORMED")]
    [InlineData("bad.xlsx", "PK\u0003\u0004 truncated", "IMPORT_MALFORMED")]
    [InlineData("bad.zip", "PK\u0003\u0004 truncated", "IMPORT_MALFORMED")]
    [InlineData("bad.txt", "hello", "IMPORT_UNSUPPORTED_FORMAT")]
    public void Damaged_or_unknown_files_are_refused(string name, string content, string code)
    {
        var path = Write(name, Encoding.UTF8.GetBytes(content));
        Assert.Equal(code, Assert.Throws<ImportException>(() => UserFileReader.Read(path)).Code);
    }

    private static byte[] Zip(params (string Name, byte[] Content)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var output = zip.CreateEntry(name).Open();
                output.Write(content);
            }
        }

        return stream.ToArray();
    }

    [Fact]
    public void Csv_bundle_with_a_path_entry_is_refused()
    {
        var path = Write("evil.zip", Zip(("manifest.json", "{}"u8.ToArray()), ("../evil.csv", "x"u8.ToArray())));
        Assert.Equal("IMPORT_ZIP_ENTRY", Assert.Throws<ImportException>(() => UserFileReader.Read(path)).Code);
    }

    [Fact]
    public void Invalid_record_rejects_the_whole_file()
    {
        var before = Active();
        var ex = Assert.Throws<ImportException>(() => Plan("v.json", Vehicle("New", "Car", 1990, "Z")));
        Assert.Equal("DEFS_INVALID", ex.Code);
        Assert.Equal(before, Active());
    }

    [Fact]
    public async Task Reviewed_records_are_never_replaced()
    {
        var bytes = Vehicle("seedmake", "one", 2015, "A1");
        var abort = Plan("c.json", bytes);
        Assert.False(abort.CanApply);
        Assert.Equal(1, abort.Count(ImportAction.Blocked));

        var replace = Plan("c.json", bytes, ImportPolicy.ReplaceImported);
        Assert.Equal(1, replace.Count(ImportAction.KeptExisting));
        Assert.False(replace.CanApply);
        Assert.Equal(2012, (await _data.Reader!.SearchAsync("SeedMake", null, null, null, Ct))[0].YearTo);
    }

    [Fact]
    public async Task Own_import_can_be_replaced_and_undone()
    {
        Assert.True(_service.Apply(Plan("a.json", Vehicle("New", "Car", 2012, "Z"))).Success);
        var afterFirst = Active();
        var plan = Plan("b.json", Vehicle("New", "Car", 2014, "Z"), ImportPolicy.ReplaceImported);
        Assert.Equal(1, plan.Count(ImportAction.Replace));
        Assert.True(_service.Apply(plan).Success);
        Assert.Equal(2014, (await _data.Reader!.SearchAsync("New", null, null, null, Ct))[0].YearTo);

        Assert.True(_service.Undo().Success);
        Assert.Equal(afterFirst, Active());
        Assert.False(_service.CanUndo);
    }

    [Fact]
    public void Stale_preview_is_refused_and_changes_nothing()
    {
        var first = Plan("a.json", Vehicle("New", "Car", 2012, "Z"));
        var second = Plan("b.json", Vehicle("Other", "Car", 2012, "Y"));
        Assert.True(_service.Apply(first).Success);
        var installed = Active();

        Assert.Equal("IMPORT_PREVIEW_STALE", _service.Apply(second).Code);
        Assert.Equal(installed, Active());
    }

    private static (Ed25519PrivateKeyParameters Priv, byte[] Pub) NewKey()
    {
        var gen = new Ed25519KeyPairGenerator();
        gen.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        var pair = gen.GenerateKeyPair();
        return ((Ed25519PrivateKeyParameters)pair.Private, ((Ed25519PublicKeyParameters)pair.Public).GetEncoded());
    }

    private static byte[] Sign(Ed25519PrivateKeyParameters key, string domain, byte[] data)
    {
        var msg = Encoding.UTF8.GetBytes(domain).Concat(data).ToArray();
        var signer = new Ed25519Signer();
        signer.Init(true, key);
        signer.BlockUpdate(msg, 0, msg.Length);
        return Encoding.UTF8.GetBytes(Convert.ToBase64String(signer.GenerateSignature()));
    }

    private byte[] Package(bool tamper = false)
    {
        var payload = Encoding.UTF8.GetBytes(Seed.Replace("\"data_version\":1", "\"data_version\":2")
            .Replace("SeedMake", "OfficialMake"));
        var sha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var manifest = Encoding.UTF8.GetBytes(
            "{\"format\":1,\"package_version\":1,\"data_version\":2,\"created_at\":\"2026-06-01T00:00:00Z\",\"expires_at\":null,"
            + "\"min_app_format\":1,\"payload_file\":\"vehicle-definitions.json\",\"payload_sha256\":\"" + sha
            + "\",\"payload_size\":" + payload.Length + ",\"key_id\":\"rel-1\"}");
        var keyset = Encoding.UTF8.GetBytes(
            "{\"keyset_version\":1,\"issued_at\":\"2026-01-01T00:00:00Z\",\"keys\":[{\"key_id\":\"rel-1\",\"public_key\":\""
            + Convert.ToBase64String(_release.Pub)
            + "\",\"not_before\":\"2026-01-01T00:00:00Z\",\"not_after\":\"2027-01-01T00:00:00Z\"}],\"revoked\":[]}");
        var manifestSig = Sign(_release.Priv, DefinitionPackageVerifier.ManifestDomain, manifest);
        if (tamper) payload[^3] ^= 1;
        return Zip(
            ("vehicle-definitions.json", payload),
            ("manifest.json", manifest),
            ("manifest.sig", manifestSig),
            ("keyset.json", keyset),
            ("keyset.sig", Sign(_root.Priv, DefinitionPackageVerifier.KeysetDomain, keyset)));
    }

    [Fact]
    public async Task Signed_package_installs_and_keeps_user_records()
    {
        Assert.True(_service.Apply(Plan("a.json", Vehicle("New", "Car", 2012, "Z"))).Success);
        var plan = Plan("p.carpkg", Package());
        Assert.Equal(1, plan.Count(ImportAction.Add));
        Assert.Equal(1, plan.Count(ImportAction.Remove));

        var result = _service.Apply(plan);

        Assert.True(result.Success, result.Code + " " + result.Message);
        Assert.Equal(2, await CountAsync());
        Assert.Single(await _data.Reader!.SearchAsync("OfficialMake", null, null, null, Ct));
        Assert.Single(await _data.Reader!.SearchAsync("New", null, null, null, Ct));
        Assert.False(_service.CanUndo);
    }

    [Fact]
    public void Tampered_signed_package_is_refused()
    {
        var before = Active();
        Assert.Equal("PAYLOAD_HASH_MISMATCH", Assert.Throws<ImportException>(() => Plan("p.carpkg", Package(tamper: true))).Code);
        Assert.Equal(before, Active());
    }

    [Fact]
    public void Signed_package_without_trusted_keys_is_refused()
    {
        var service = new VehicleImportService(_data, () => null);
        var document = UserFileReader.Read(Write("p.carpkg", Package()));
        Assert.Equal("TRUST_NO_KEYS",
            Assert.Throws<ImportException>(() => service.Plan(document, ImportPolicy.AbortOnConflict)).Code);
    }
}
