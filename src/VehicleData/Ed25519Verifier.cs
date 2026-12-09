using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace VehicleData;

/// <summary>
/// Ed25519 (RFC 8032, pure) signature check. The only place that touches the crypto library: if the owner chooses
/// another algorithm or library (see PACKAGE_SIGNING_DESIGN.md section 6), only this file changes.
/// </summary>
public static class Ed25519Verifier
{
    public const int PublicKeySize = 32;
    public const int SignatureSize = 64;

    /// <summary>True only for a valid signature; any malformed input returns false and never throws.</summary>
    public static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
    {
        if (publicKey.Length != PublicKeySize || signature.Length != SignatureSize)
            return false;

        try
        {
            var key = new Ed25519PublicKeyParameters(publicKey.ToArray(), 0);
            var verifier = new Ed25519Signer();
            verifier.Init(false, key);
            var data = message.ToArray();
            verifier.BlockUpdate(data, 0, data.Length);
            return verifier.VerifySignature(signature.ToArray());
        }
        catch (Exception)
        {
            // Any library error on hostile input means "not verified".
            return false;
        }
    }
}
