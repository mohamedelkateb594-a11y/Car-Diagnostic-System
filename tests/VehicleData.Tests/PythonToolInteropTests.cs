using System.Text;
using VehicleData;

namespace VehicleData.Tests;

/// <summary>
/// Interoperability: this package was produced by tools/package-signing/pkgsign.py with throw-away test keys
/// (the private keys were deleted; only the root PUBLIC key and the signed files are kept here). It proves that the
/// release tool and the C# verifier agree on the format, domain prefixes and encodings. The data is invented.
/// </summary>
public sealed class PythonToolInteropTests
{
    private const string RootPublicB64 = "iK+XyZG56vXtbL0sPaqWeywmI5lfrOnfh52aVt1Wr6E=";

    private static byte[] B(string base64) => Convert.FromBase64String(base64);

    private static SignedPackageContent Package(byte[]? payload = null) => new(
        B("eyJmb3JtYXQiOjEsInBhY2thZ2VfdmVyc2lvbiI6MSwiZGF0YV92ZXJzaW9uIjozLCJjcmVhdGVkX2F0IjoiMjAyNi0wNi0wMVQwMDowMDowMFoiLCJleHBpcmVzX2F0IjpudWxsLCJtaW5fYXBwX2Zvcm1hdCI6MSwicGF5bG9hZF9maWxlIjoidmVoaWNsZS1kZWZpbml0aW9ucy5qc29uIiwicGF5bG9hZF9zaGEyNTYiOiIwZjI4ZDg4OGY2OGIxYzc2Yjg0M2NiZWJjZDE1MzdhYmE3NDZmMjZiNTg2Y2M0NWYyNzdlOWI3MjYwMGQwMTg1IiwicGF5bG9hZF9zaXplIjoxMjIsImtleV9pZCI6InJlbC0xIn0="),
        Encoding.ASCII.GetString(B("Wmh0TCtwcTVYeDdCUUhUS2hMTjE5Zy9TUUY2MmFGa3pBRGxFQ0JGV0Z1OFlVOGxzYytkWnhDUm80cXJwYWNGVEpoeW5rREg3TENtek1zUXVydjhKRGc9PQ==")),
        payload ?? B("eyJtZXRhIjp7ImZvcm1hdF92ZXJzaW9uIjoxLCJkYXRhX3ZlcnNpb24iOjN9LCJzb3VyY2VzIjpbeyJrZXkiOiJzIiwibmFtZSI6Im4iLCJsaWNlbnNlIjoibCIsInZlcmlmaWNhdGlvbiI6InN0YW5kYXJkIn1dfQo="),
        B("eyJrZXlzZXRfdmVyc2lvbiI6MSwiaXNzdWVkX2F0IjoiMjAyNi0xMi0xMFQwNToyNjozMFoiLCJrZXlzIjpbeyJrZXlfaWQiOiJyZWwtMSIsInB1YmxpY19rZXkiOiJLY3I0T3ZqdDNWRmt0ZUhPWHlWRGdqZTNxQm9Kc2ZlUUpnWXo5SmpYeW9RPSIsIm5vdF9iZWZvcmUiOiIyMDI2LTAxLTAxVDAwOjAwOjAwWiIsIm5vdF9hZnRlciI6IjIwMjctMDEtMDFUMDA6MDA6MDBaIn1dLCJyZXZva2VkIjpbXX0="),
        Encoding.ASCII.GetString(B("SVJ2UDlXVTIrWFFqRjJnS2xkQmdlMng2L25VNWxpTWN1dVFUczFzMTB4MlQxTTRwTUxxNlgrdGJRZm9LZmhjUHJKUHFCazFRUy8yS0cxMjFsbVliQ0E9PQ==")));

    [Fact]
    public void Package_made_by_the_python_release_tool_is_accepted()
    {
        var verifier = new DefinitionPackageVerifier(new[] { B(RootPublicB64) });

        var r = verifier.Verify(Package(), new PackageTrustState(0, 0), DateTimeOffset.Parse("2026-12-09T00:00:00Z"));

        Assert.True(r.Ok, r.Code + ": " + r.Message);
        Assert.Equal(3, r.Package!.DataVersion);
        Assert.Equal("rel-1", r.Package.KeyId);
    }

    [Fact]
    public void Python_tool_package_is_rejected_when_the_payload_changes()
    {
        var verifier = new DefinitionPackageVerifier(new[] { B(RootPublicB64) });
        var tampered = Package().Payload.Concat(new byte[] { 0x20 }).ToArray();

        var r = verifier.Verify(Package(tampered), new PackageTrustState(0, 0), DateTimeOffset.Parse("2026-12-09T00:00:00Z"));

        Assert.Equal("PAYLOAD_HASH_MISMATCH", r.Code);
    }

    [Fact]
    public void Python_tool_package_is_rejected_for_a_different_root_key()
    {
        var verifier = new DefinitionPackageVerifier(new[] { new byte[32] });

        var r = verifier.Verify(Package(), new PackageTrustState(0, 0), DateTimeOffset.Parse("2026-12-09T00:00:00Z"));

        Assert.Equal("KEYSET_SIGNATURE_INVALID", r.Code);
    }
}
