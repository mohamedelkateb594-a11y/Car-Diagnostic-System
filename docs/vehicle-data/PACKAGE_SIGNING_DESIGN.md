# Design: signing and verifying definition update packages with Ed25519

Status: **DESIGN ONLY – nothing is implemented, no dependency is added.** Owner decision 2026-12-02: use Ed25519;
do not build the update system yet; keep SHA-256 as an additional integrity check, never a substitute for the signature.
Author: Developer B.

## 1. Threat model
Assets: definition data (DTC text, PID formulas, ECU addresses, service risk levels). A tampered file could make the
safety layer misjudge a service or show wrong diagnoses.
Attackers: someone who can replace the file in transit or on disk (network, shared PC, compromised mirror, malicious
USB); someone replaying an old valid package (rollback); someone who steals a signing key.
Out of scope: a fully compromised machine/OS; correctness or licensing of the data (provenance review stays mandatory).

## 2. Package format (detached signature, no JSON canonicalisation)
A package is a folder or zip with three files:
- `vehicle-definitions.json` – the payload (format of `src/VehicleData/README.md`), signed as **raw bytes**.
- `manifest.json` – small JSON:
  ```
  { "format": 1, "package_version": 12, "data_version": 12, "created_at": "2026-12-02T00:00:00Z",
    "expires_at": null, "min_app_format": 1, "payload_file": "vehicle-definitions.json",
    "payload_sha256": "<64 hex>", "payload_size": 24728, "key_id": "rel-2026-01" }
  ```
- `manifest.sig` – 64-byte Ed25519 signature (base64 text) over the **exact bytes of manifest.json**, prefixed by the
  domain-separation string `CDS-VDEF-MANIFEST-v1\n` (so a signature can never be reused for another purpose).
Signing raw bytes avoids canonicalisation bugs. The manifest binds version, date, size and the payload hash; the
SHA-256 is therefore covered by the signature and remains an extra integrity check on the payload.

## 3. Keys and trust
Two levels, so the everyday signing key can be rotated or revoked without shipping a new app for every change:
- **Root key** (Ed25519, offline, long-lived): signs the *key set*. Its public key (plus one backup root public key,
  generated at the same time and stored separately) is compiled into the app as a resource.
- **Release keys** (Ed25519, short-lived, e.g. 12 months): sign packages. Listed in `keyset.json`:
  ```
  { "keyset_version": 3, "issued_at": "...",
    "keys": [ { "key_id": "rel-2026-01", "public_key": "<base64 32 bytes>", "not_before": "...", "not_after": "..." } ],
    "revoked": [ { "key_id": "rel-2025-01", "revoked_at": "...", "reason": "..." } ] }
  ```
  `keyset.sig` = root signature over the exact bytes of `keyset.json` with prefix `CDS-VDEF-KEYSET-v1\n`.
- Private-key handling: root key on an offline machine or hardware token, never in the repository, CI secrets or the
  app; release key held by the release owner on a hardware token or encrypted store; signing is a manual release step.
  Two people hold backups of the root key in separate secure places.
- **Rotation:** publish a new `keyset.json` (higher `keyset_version`) adding the new release key before the old one
  expires; both are valid during an overlap; the old key is then dropped or revoked.
- **Revocation:** a revoked `key_id` is refused even if its signature is valid and inside its time window. Revocation
  travels in a new signed keyset; the app remembers the highest `keyset_version` it has accepted.
- **Root compromise or rotation:** only by shipping a new application build with a new embedded root key (documented
  emergency procedure); the backup root key makes this possible without trusting the compromised key.

## 4. Verification algorithm (runs completely before any write)
1. Size limits on all files; reject anything over the limit (payload max 16 MB, manifest/keyset max 64 KB).
2. Keyset: verify `keyset.sig` with the embedded root key(s); require `keyset_version` ≥ the stored one; otherwise ignore
   the new keyset and keep the stored one.
3. Manifest: parse; require `format` = 1 and `min_app_format` ≤ app format; `payload_file` must be exactly the expected
   name (no paths).
4. Look up `key_id` in the keyset; check it is not revoked and that `created_at` is inside `not_before`..`not_after`.
5. Verify the Ed25519 signature of `manifest.json` with that public key. Any failure → reject.
6. Hash the payload bytes; compare with `payload_sha256` and `payload_size` (constant-time compare for the hash).
7. Anti-rollback: require `package_version` > the highest accepted version stored locally; require `expires_at` (if set)
   to be in the future.
8. Run `VehicleDefinitionLoader.Parse` on the payload (full structural validation, `ContainsSampleData` must be false
   for production builds); require `meta.data_version` = manifest `data_version`.
9. Only now install: write to a temporary file in the same folder, flush, atomically replace the active file, keep the
   previous file as `.previous` for manual restore, then store the new highest `package_version`/`keyset_version`.
10. Append an audit entry: time, package_version, key_id, payload hash, result.
Every rejection returns a specific error code; the active data is never touched on failure.

## 5. Why this resists the listed attacks
| Attack | Defence |
|---|---|
| Replace file on disk or in transit | Signature check fails; attacker cannot recompute it without a release key |
| Replace payload, keep manifest | Payload hash/size mismatch |
| Replay older valid package | `package_version` must increase; optional `expires_at` |
| Stolen release key | Revocation through a root-signed keyset; short key lifetime |
| Cross-protocol signature reuse | Domain-separation prefixes for manifest and keyset |
| Oversized/malformed input | Size limits; strict loader; all-or-nothing |
| Power loss during install | Temp file + atomic replace; old file retained |

Limit: a rollback below the locally stored version counter is stopped, but a user who restores an old *file* by hand
bypasses it by design (manual restore is an explicit action).

## 6. Implementation prerequisites (each needs separate owner approval)
- **Ed25519 verification in C#:** to be confirmed in a short spike (no code added now) whether .NET 10 provides it in the
  base class library. If not, a vetted library is a **new dependency** (candidates to evaluate: NSec.Cryptography which
  needs libsodium native code and therefore conflicts with the "no new native libraries" rule; BouncyCastle.Cryptography,
  managed, MIT). No hand-written cryptography. If no acceptable library exists, the fallback is ECDSA P-256 from
  `System.Security.Cryptography` (no dependency) with the same envelope and `alg` field – owner decision needed.
- **Signing tool:** done outside the repo by the owner (e.g. `openssl pkeyutl -sign` with an Ed25519 key, or minisign);
  a small script may be added to `tools/` that only calls such a tool; it adds no Python package.
- **Python-side verification** (optional, for CI): needs the `cryptography` package (new dependency) – not planned.

## 7. Test plan (when implemented)
RFC 8032 test vectors; valid package accepted; flipped bit in payload/manifest/signature rejected; unknown, expired,
not-yet-valid and revoked `key_id` rejected; lower or equal `package_version` rejected; keyset with lower version ignored;
manifest with path in `payload_file` rejected; truncated files; oversized files; failure leaves the active file unchanged;
interrupted install leaves the old file usable.

## 8. Open decisions for the owner
1. Ed25519 library vs ECDSA P-256 fallback (section 6).
2. Who holds the root and release keys; backup procedure; release key lifetime.
3. Whether unsigned packages may ever be installed (recommended: only in an explicit, labelled developer mode that is
   compiled out of release builds).
4. Distribution channel and update UI (not part of this design).
