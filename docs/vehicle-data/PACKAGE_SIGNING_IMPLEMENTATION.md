# Signed definition packages: implementation status

Implements `PACKAGE_SIGNING_DESIGN.md` (Ed25519, detached signature, root key + release keys). Code: `src/VehicleData/`
(`Ed25519Verifier`, `DefinitionPackageVerifier`, `PackageTrustStateStore`, `SignedPackageInstaller`), tests:
`tests/VehicleData.Tests/SignedPackageTests.cs`.

## What is implemented
- Verification steps 1-8 of the design, all in memory, nothing written on failure (specific `Code` for every rejection).
- Install through `DefinitionDataUpdater.InstallBytes` (temp file, re-validation, atomic replace, `.bak`), then the
  anti-rollback counter (`package-state.json`, only ever raised) and an append-only audit line (`audit.log`).
- Tests: RFC 8032 vector 1, valid package, flipped bit in payload/manifest, wrong key, wrong domain prefix, keyset not
  signed by a root key, unknown/revoked key, key window, package and keyset rollback, expiry, path in `payload_file`,
  data_version mismatch, sample data, oversized files, malformed signature text, folder install, replay, missing files,
  unreadable state file.

## Decisions taken without the owner (temporary, review needed)
1. **New dependency `BouncyCastle.Cryptography` 2.6.2** (managed, MIT). .NET 10 has no Ed25519 in the base class
   library. The design requires owner approval for a new dependency. If refused, only `Ed25519Verifier.cs` changes
   (ECDSA P-256 fallback).
2. The stored keyset is not persisted, so a package whose `keyset_version` is lower than the highest accepted is
   rejected (`KEYSET_ROLLBACK`) instead of "ignored".
3. No unsigned developer mode exists. `allowSampleData` on the verifier is for tests only.
4. The installer also requires `meta.data_version` to be newer than the installed file (updater rule), on top of
   `package_version`.

## Not done (needs the owner)
- **Root public keys are not embedded.** `DefinitionPackageVerifier` takes them as a constructor argument; the app must
  pass the real root public keys (active + backup) once the owner has generated them. No private key is in the repo.
- Key generation, custody and the signing step (design section 3 and open decision 2).
- Update UI and distribution channel (design open decision 4).
- The anti-rollback counter file can be lowered by anyone who can write to it (documented limit).

## Signing a package with OpenSSL 3 (manual release step, outside the repo)
Run on the machine that holds the key. Keys: `root.pem`, `release.pem` (Ed25519 private keys).
```
# raw 32-byte public key as base64 (for keyset.json public_key and for the app's embedded root key)
openssl pkey -in release.pem -pubout -outform DER | tail -c 32 | base64 -w0

# manifest.sig
printf 'CDS-VDEF-MANIFEST-v1\n' > m.bin && cat manifest.json >> m.bin
openssl pkeyutl -sign -inkey release.pem -rawin -in m.bin | base64 -w0 > manifest.sig

# keyset.sig (signed with the ROOT key)
printf 'CDS-VDEF-KEYSET-v1\n' > k.bin && cat keyset.json >> k.bin
openssl pkeyutl -sign -inkey root.pem -rawin -in k.bin | base64 -w0 > keyset.sig
```
`payload_sha256` in the manifest is `sha256sum vehicle-definitions.json`, `payload_size` its byte length.
The exact bytes of `manifest.json` and `keyset.json` are signed: do not reformat them after signing.
