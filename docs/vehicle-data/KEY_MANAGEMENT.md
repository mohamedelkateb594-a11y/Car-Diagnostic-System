# Signing key management (Developer B)

Update packages are signed with Ed25519. The application trusts **only public keys**. This page is the procedure for
creating, storing, using, rotating and revoking the keys. The tool is `tools/package-signing/pkgsign.py`
(`pip install cryptography`); the design is in `PACKAGE_SIGNING_DESIGN.md`.

## What may be in GitHub

| item | in the repository? |
|---|---|
| root and release **private** keys, passphrases | **Never.** |
| root **public** keys + fingerprints | Yes: `data/trust/root-public-keys.json` (the app reads it). |
| `keyset.json` / `keyset.sig`, signed packages | Yes or on a download server: public by design. |

Guards in the repository: `.gitignore` blocks the usual key file names; the test `NoPrivateKeysInRepoTests` fails the
build if a PEM private key or a key file name is found; `TrustedRootKeys` refuses a trust file that contains private
key material. Owner action recommended: turn on GitHub secret scanning and push protection in the repository settings.

## Keys and who holds them

| key | signs | where the private key lives | lifetime |
|---|---|---|---|
| **root (active)** | `keyset.json` only | offline: encrypted USB or hardware token, 2 copies in 2 places | years |
| **root (backup)** | used only after a root compromise | offline, separate place from the active one | years |
| **release** | `manifest.json` of each package | the release machine only, passphrase-protected, disk-encrypted | short (e.g. 12 months) |

The root key is not needed to publish a package; it is needed only to sign a new key set (new or revoked release keys).

## One-time ceremony (owner, on an offline or at least trusted, malware-free computer)

1. Create a folder **outside** any git working tree, on encrypted storage (BitLocker or similar on Windows).
   On Windows the file mode 0600 set by the tool does not restrict access, so the encryption of the folder matters.
2. Create the keys. Type the passphrase when asked; use `--passphrase-env` only for automation.

       python tools/package-signing/pkgsign.py keygen --out-dir <SECURE_DIR> --name root-2026
       python tools/package-signing/pkgsign.py keygen --out-dir <SECURE_DIR> --name root-backup-2026
       python tools/package-signing/pkgsign.py keygen --out-dir <SECURE_DIR> --name release-2026-1

   The tool refuses to write inside a git working tree and never overwrites existing keys.
3. Compute the fingerprint of each root public key (lower-case hex SHA-256 of the 32 raw bytes):

       base64 -d < root-2026.public.b64 | sha256sum

   On Windows PowerShell:
   `[BitConverter]::ToString([Security.Cryptography.SHA256]::HashData([Convert]::FromBase64String((Get-Content root-2026.public.b64).Trim()))).Replace('-','').ToLower()`
4. Write down both fingerprints on paper or read them out over a second channel. This is what protects against a
   swapped key later.
5. Back up the private keys: two encrypted copies in two places. Store the passphrases in a password manager, **not**
   next to the key files and not in chat or e-mail.
6. Add the **public** keys to `data/trust/root-public-keys.json` in a pull request (exactly one `active`, one
   `backup`). The format is checked on load and by tests: the fingerprint you paste must match the key.

       { "format_version": 1, "keys": [
         { "id": "root-2026", "role": "active", "public_key": "<base64>", "fingerprint_sha256": "<hex>" },
         { "id": "root-backup-2026", "role": "backup", "public_key": "<base64>", "fingerprint_sha256": "<hex>" } ] }

   The reviewer compares the fingerprints with the paper/second channel before merging.
7. The application builds its verifier with `TrustedRootKeys.LoadFile(path).CreateVerifier()`.

## Publishing a package (release machine)

1. Create or update the key set with the root key (offline step, only when the release keys change). The `--key`
   value is `KEY_ID|PUBLIC_B64|NOT_BEFORE|NOT_AFTER`; `keyset_version` must only ever increase.

       python tools/package-signing/pkgsign.py keyset --root-key <root private> --keyset-version 1 \
         --key "release-2026-1|<release public b64>|2026-12-01|2027-12-01" --out-dir keyset-out

2. Build the package with the release key, then **verify it with the root public key before shipping**:

       python tools/package-signing/pkgsign.py package --payload vehicle-definitions.json --package-version 2 \
         --release-key <release private> --key-id release-2026-1 --keyset-dir keyset-out --out-dir pkg-out
       python tools/package-signing/pkgsign.py verify --package-dir pkg-out --root-public <root public b64>

3. Never reformat `manifest.json` or `keyset.json` after signing.

## Automation (CI)

Pull request workflows get **no** signing secrets. If releases are ever automated: only the release key (never a root
key), only in a protected GitHub Environment with required reviewers, only on a protected branch or tag.

## Rotation, revocation, incidents

| situation | action |
|---|---|
| release key expiring | create a new release key, sign a new key set (higher `keyset_version`) containing both, publish packages with the new key |
| release key lost or leaked | sign a new key set (higher `keyset_version`) with `--revoke <key id>`; ship a new package signed by a new release key; the app rejects the revoked key and older key sets |
| **root key leaked** | stop signing; generate a new root pair on a clean machine; ship an application update whose `root-public-keys.json` trusts the new root (the backup root, if it is still safe); old packages signed by the leaked root can no longer be trusted by new builds |
| passphrase forgotten and no backup | the key cannot be recovered; use the backup root to start a new chain as above |

If a private key was ever committed, pushed, pasted into chat or e-mailed, treat that key as compromised even after
the file is deleted: the history keeps it.

## Not covered here

Hardware tokens (HSM/YubiKey), key escrow and an audit of the release machine are owner decisions; the tool uses
software keys in PEM files.
