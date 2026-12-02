# Design proposal: signing and verifying database update packages (PROPOSAL, NOT IMPLEMENTED)

Author: Developer B. Date: 2026-12-02. Needs owner approval before any code or dependency is added.

## 1. Problem
Update packages (`update_vN.json`) carry a SHA-256 of their payload. That detects corruption only. Anyone who can
replace the package can also recompute the hash, so SHA-256 does **not** prove who produced it. Applying
unauthenticated data would let a tampered DTC/PID/service definition (including `risk_level`) reach the safety layer.

## 2. Goals
- Only packages signed by the project's release key are applied.
- Verification happens before any write to the database; failure leaves the database unchanged.
- Rollback and replay protection (strictly increasing version, already enforced).
- Key rotation and revocation without rebuilding old releases.
- Keep SHA-256 as the integrity check; the signature is added, not substituted.

## 3. Proposed format
Package = JSON envelope:
```
{
  "format": 1,
  "version": 12,
  "created_at": "2026-12-02T00:00:00Z",
  "min_schema": 2,
  "payload_sha256": "<hex of canonical payload bytes>",
  "payload": { ... records ... },
  "signature": { "alg": "ed25519", "key_id": "vdb-2026-01", "sig": "<base64>" }
}
```
- Signed bytes: the canonical serialisation (UTF-8, sorted keys, no whitespace) of every field except `signature`.
  The signature therefore covers version, date, schema and payload hash, not only the payload.
- Algorithm: Ed25519 (small keys and signatures, deterministic, no parameter choices).

## 4. Keys
- Private release key: held offline by the project owner (hardware token or offline machine). Never in the repository,
  CI secrets for PR builds, or the app.
- Public keys: shipped inside the application (embedded resource) as a `trusted_keys` list with `key_id`, `not_before`,
  `not_after`. Rotation = ship a new app version that adds the new key; old key stays until its `not_after`.
- Revocation: a signed `revoked_key_ids` list inside the app, plus a minimum accepted `version`; a package signed by a
  revoked key is refused even if the signature is valid.

## 5. Verification flow (before any database write)
1. Parse JSON with size limit; reject unknown `format`.
2. Recompute canonical bytes and SHA-256; compare with `payload_sha256`.
3. Look up `key_id` in the app's trusted keys; check validity window and revocation.
4. Verify the Ed25519 signature.
5. Check `version` is greater than the installed data version and `min_schema` is supported.
6. Run the existing schema/provenance validation (`validate`) on the payload.
7. Apply in one transaction; record package version, key_id, hash and time in an audit table.
Any failure: reject with a specific reason, database unchanged.

## 6. Implementation options (each needs approval)
- Python tool (`vehicle_db`): standard library has no Ed25519. Signing is done by the owner with an external tool
  (e.g. `openssl pkeyutl -sign` with an Ed25519 key, or `minisign`/`signify`) outside the repo; verification in Python
  would need the `cryptography` package (**new dependency**, not added).
- C# app: .NET 10 has no built-in Ed25519 in the base class library; options are `NSec.Cryptography` or
  `BouncyCastle.Cryptography` (**new dependency**), or ECDSA P-256 via `System.Security.Cryptography` with **no new
  dependency** (larger signatures, still sound). Recommendation if no new package is accepted: use ECDSA P-256
  (SHA-256) instead of Ed25519; the envelope above is unchanged except `alg`.

## 7. Out of scope / risks
- Signing proves origin and integrity, not that the data is correct or licensed; provenance review stays mandatory.
- Distribution channel (HTTPS, hosting, update UI) is not designed here.
- Secure key storage is an operational responsibility of the owner.

## 8. Decisions needed from the owner
1. Algorithm: Ed25519 (needs a package) or ECDSA P-256 (no new package).
2. Who holds the release key and how it is backed up.
3. Whether unsigned packages may be accepted at all (recommended: only in a clearly labelled developer mode).
4. Approval to implement after the SQLite decision is made.
