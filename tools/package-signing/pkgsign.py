#!/usr/bin/env python3
"""Release tooling for signed definition packages (Ed25519).

Runs on the RELEASE MACHINE only. It never runs inside the application and the private keys it creates must never be
copied into the application, the repository, CI secrets of pull requests, or chat/e-mail.

Commands
  keygen    create an Ed25519 key pair (private PEM, public key as base64 of the raw 32 bytes)
  keyset    create and sign keyset.json (signed with the ROOT private key)
  package   create a signed package folder from a definition file (signed with a RELEASE private key)
  verify    check a package folder against a root public key (independent check of what the app will do)

Message signed = ASCII domain prefix + exact file bytes (see docs/vehicle-data/PACKAGE_SIGNING_DESIGN.md):
  manifest: b"CDS-VDEF-MANIFEST-v1\\n" + manifest.json     keyset: b"CDS-VDEF-KEYSET-v1\\n" + keyset.json
Do not reformat manifest.json / keyset.json after signing.
"""
from __future__ import annotations

import argparse
import base64
import getpass
import hashlib
import json
import os
import re
import shutil
import sys
from datetime import datetime, timezone
from pathlib import Path

from cryptography.exceptions import InvalidSignature
from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey, Ed25519PublicKey

MANIFEST_DOMAIN = b"CDS-VDEF-MANIFEST-v1\n"
KEYSET_DOMAIN = b"CDS-VDEF-KEYSET-v1\n"
PAYLOAD_NAME = "vehicle-definitions.json"
KEY_ID_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")


class ToolError(Exception):
    pass


def _utc(text: str) -> str:
    try:
        parsed = datetime.fromisoformat(text.replace("Z", "+00:00"))
    except ValueError as ex:
        raise ToolError(f"not an ISO-8601 date: {text}") from ex
    if parsed.tzinfo is None:
        parsed = parsed.replace(tzinfo=timezone.utc)
    return parsed.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def _inside_git_repo(path: Path) -> bool:
    for parent in [path.resolve(), *path.resolve().parents]:
        if (parent / ".git").exists():
            return True
    return False


def _passphrase(env_name: str | None, confirm: bool) -> bytes | None:
    if env_name:
        value = os.environ.get(env_name)
        if not value:
            raise ToolError(f"environment variable {env_name} is empty or not set")
        return value.encode()
    if not sys.stdin.isatty():
        return None
    first = getpass.getpass("Passphrase for the private key (empty = none, NOT recommended): ")
    if not first:
        return None
    if confirm and getpass.getpass("Repeat passphrase: ") != first:
        raise ToolError("passphrases do not match")
    return first.encode()


def _load_private(path: Path, passphrase_env: str | None) -> Ed25519PrivateKey:
    data = path.read_bytes()
    password = None
    if b"ENCRYPTED" in data:
        password = _passphrase(passphrase_env, confirm=False)
        if password is None:
            raise ToolError("the private key is encrypted: set --passphrase-env or run interactively")
    key = serialization.load_pem_private_key(data, password=password)
    if not isinstance(key, Ed25519PrivateKey):
        raise ToolError("not an Ed25519 private key")
    return key


def _public_b64(key: Ed25519PublicKey) -> str:
    raw = key.public_bytes(serialization.Encoding.Raw, serialization.PublicFormat.Raw)
    return base64.b64encode(raw).decode()


def _sign_b64(key: Ed25519PrivateKey, domain: bytes, data: bytes) -> str:
    return base64.b64encode(key.sign(domain + data)).decode()


def _public_from_b64(text: str) -> Ed25519PublicKey:
    raw = base64.b64decode(text.strip(), validate=True)
    if len(raw) != 32:
        raise ToolError("public key must be 32 raw bytes (base64)")
    return Ed25519PublicKey.from_public_bytes(raw)


def cmd_keygen(args: argparse.Namespace) -> None:
    out = Path(args.out_dir)
    if _inside_git_repo(out):
        raise ToolError("refusing to write a private key inside a git working tree; choose a folder outside the repository")
    if not KEY_ID_RE.match(args.name):
        raise ToolError("--name may contain letters, digits, '.', '_', '-' only")
    out.mkdir(parents=True, exist_ok=True)
    private_path = out / f"{args.name}.private.pem"
    public_path = out / f"{args.name}.public.b64"
    if private_path.exists() or public_path.exists():
        raise ToolError("key files already exist; refusing to overwrite")

    password = _passphrase(args.passphrase_env, confirm=True)
    key = Ed25519PrivateKey.generate()
    encryption = (
        serialization.BestAvailableEncryption(password) if password else serialization.NoEncryption()
    )
    fd = os.open(private_path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    with os.fdopen(fd, "wb") as handle:
        handle.write(
            key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8, encryption)
        )
    public_path.write_text(_public_b64(key.public_key()) + "\n", encoding="ascii")
    print(f"private key : {private_path}  (keep offline, back it up, never commit)")
    print(f"public key  : {public_path}")
    print(f"public (b64): {_public_b64(key.public_key())}")
    if not password:
        print("WARNING: the private key is NOT encrypted.", file=sys.stderr)


def cmd_keyset(args: argparse.Namespace) -> None:
    root = _load_private(Path(args.root_key), args.passphrase_env)
    keys = []
    for spec in args.key:
        parts = spec.split("|")
        if len(parts) != 4:
            raise ToolError("--key must be KEY_ID|PUBLIC_B64|NOT_BEFORE|NOT_AFTER")
        key_id, pub, not_before, not_after = parts
        if not KEY_ID_RE.match(key_id):
            raise ToolError(f"invalid key id: {key_id}")
        _public_from_b64(pub)
        keys.append(
            {"key_id": key_id, "public_key": pub, "not_before": _utc(not_before), "not_after": _utc(not_after)}
        )
    if not keys:
        raise ToolError("at least one --key is required")
    keyset = {
        "keyset_version": args.keyset_version,
        "issued_at": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "keys": keys,
        "revoked": [{"key_id": k} for k in args.revoke or []],
    }
    out = Path(args.out_dir)
    out.mkdir(parents=True, exist_ok=True)
    data = json.dumps(keyset, separators=(",", ":"), sort_keys=False).encode()
    (out / "keyset.json").write_bytes(data)
    (out / "keyset.sig").write_text(_sign_b64(root, KEYSET_DOMAIN, data), encoding="ascii")
    print(f"wrote {out / 'keyset.json'} and keyset.sig (keyset_version {args.keyset_version})")


def cmd_package(args: argparse.Namespace) -> None:
    release = _load_private(Path(args.release_key), args.passphrase_env)
    payload_path = Path(args.payload)
    payload = payload_path.read_bytes()
    try:
        data_version = int(json.loads(payload).get("meta", {}).get("data_version", 0))
    except (ValueError, AttributeError) as ex:
        raise ToolError("payload is not a valid definition JSON file") from ex
    if data_version < 1:
        raise ToolError("payload needs meta.data_version >= 1")

    keyset_dir = Path(args.keyset_dir)
    for name in ("keyset.json", "keyset.sig"):
        if not (keyset_dir / name).is_file():
            raise ToolError(f"missing {name} in {keyset_dir}")

    manifest = {
        "format": 1,
        "package_version": args.package_version,
        "data_version": data_version,
        "created_at": _utc(args.created_at) if args.created_at else datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "expires_at": _utc(args.expires_at) if args.expires_at else None,
        "min_app_format": 1,
        "payload_file": PAYLOAD_NAME,
        "payload_sha256": hashlib.sha256(payload).hexdigest(),
        "payload_size": len(payload),
        "key_id": args.key_id,
    }
    out = Path(args.out_dir)
    out.mkdir(parents=True, exist_ok=True)
    manifest_bytes = json.dumps(manifest, separators=(",", ":")).encode()
    (out / PAYLOAD_NAME).write_bytes(payload)
    (out / "manifest.json").write_bytes(manifest_bytes)
    (out / "manifest.sig").write_text(_sign_b64(release, MANIFEST_DOMAIN, manifest_bytes), encoding="ascii")
    shutil.copyfile(keyset_dir / "keyset.json", out / "keyset.json")
    shutil.copyfile(keyset_dir / "keyset.sig", out / "keyset.sig")
    print(f"package written to {out} (package_version {args.package_version}, data_version {data_version})")
    print("Run 'verify' with the root PUBLIC key before shipping it.")


def cmd_verify(args: argparse.Namespace) -> None:
    folder = Path(args.package_dir)
    root = _public_from_b64(args.root_public)
    read = lambda n: (folder / n).read_bytes()  # noqa: E731
    keyset_bytes = read("keyset.json")
    try:
        root.verify(base64.b64decode(read("keyset.sig")), KEYSET_DOMAIN + keyset_bytes)
    except InvalidSignature as ex:
        raise ToolError("keyset signature is NOT valid for this root key") from ex
    keyset = json.loads(keyset_bytes)
    manifest_bytes = read("manifest.json")
    manifest = json.loads(manifest_bytes)
    entry = next((k for k in keyset["keys"] if k["key_id"] == manifest["key_id"]), None)
    if entry is None:
        raise ToolError("manifest key_id is not in the keyset")
    if any(r["key_id"] == manifest["key_id"] for r in keyset.get("revoked", [])):
        raise ToolError("manifest key is revoked")
    try:
        _public_from_b64(entry["public_key"]).verify(
            base64.b64decode(read("manifest.sig")), MANIFEST_DOMAIN + manifest_bytes
        )
    except InvalidSignature as ex:
        raise ToolError("manifest signature is NOT valid") from ex
    if not (entry["not_before"] <= manifest["created_at"] <= entry["not_after"]):
        raise ToolError("package created_at is outside the key validity window")
    payload = read(manifest["payload_file"])
    if len(payload) != manifest["payload_size"] or hashlib.sha256(payload).hexdigest() != manifest["payload_sha256"]:
        raise ToolError("payload size/hash does not match the signed manifest")
    print(f"OK: package_version {manifest['package_version']}, data_version {manifest['data_version']}, key {manifest['key_id']}")


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)

    keygen = sub.add_parser("keygen")
    keygen.add_argument("--out-dir", required=True, help="folder OUTSIDE the repository")
    keygen.add_argument("--name", required=True, help="e.g. root-2026 or release-2026-1")
    keygen.add_argument("--passphrase-env", help="read the passphrase from this environment variable")
    keygen.set_defaults(func=cmd_keygen)

    keyset = sub.add_parser("keyset")
    keyset.add_argument("--root-key", required=True)
    keyset.add_argument("--keyset-version", type=int, required=True)
    keyset.add_argument("--key", action="append", default=[], help="KEY_ID|PUBLIC_B64|NOT_BEFORE|NOT_AFTER (repeatable; quote it in the shell)")
    keyset.add_argument("--revoke", action="append", help="key id to revoke (repeatable)")
    keyset.add_argument("--out-dir", required=True)
    keyset.add_argument("--passphrase-env")
    keyset.set_defaults(func=cmd_keyset)

    package = sub.add_parser("package")
    package.add_argument("--payload", required=True, help="vehicle definition JSON (must have meta.data_version)")
    package.add_argument("--package-version", type=int, required=True)
    package.add_argument("--release-key", required=True)
    package.add_argument("--key-id", required=True)
    package.add_argument("--keyset-dir", required=True, help="folder with keyset.json + keyset.sig from 'keyset'")
    package.add_argument("--created-at")
    package.add_argument("--expires-at")
    package.add_argument("--out-dir", required=True)
    package.add_argument("--passphrase-env")
    package.set_defaults(func=cmd_package)

    verify = sub.add_parser("verify")
    verify.add_argument("--package-dir", required=True)
    verify.add_argument("--root-public", required=True, help="base64 of the raw 32-byte root public key")
    verify.set_defaults(func=cmd_verify)
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    try:
        args.func(args)
    except ToolError as ex:
        print(f"error: {ex}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
