"""Free ECDSA P-256 release signing for unsigned CoreKin Windows releases."""
import argparse
import base64
import getpass
import hashlib
import os
from pathlib import Path
import re
import sys

from cryptography.exceptions import InvalidSignature
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec

REPO_ROOT = Path(__file__).resolve().parents[1]
RELEASE_KEY_CS = REPO_ROOT / "src" / "KinBridge.App" / "ReleaseKey.cs"
SIG_HEADER = "corekin-sig-v1"
PAYLOAD_HEADER = "corekin-release-v1"


def canonical_payload(product: str, version: str, sha256_hex: str) -> bytes:
    text = (
        f"{PAYLOAD_HEADER}\n"
        f"product={product}\n"
        f"version={version}\n"
        f"sha256={sha256_hex.lower()}\n"
    )
    return text.encode("utf-8")


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        while chunk := f.read(1024 * 1024):
            h.update(chunk)
    return h.hexdigest()


def normalize_version(version: str) -> str:
    parts = version.strip().split(".")
    if len(parts) == 3:
        parts.append("0")
    if len(parts) != 4 or not all(p.isdigit() for p in parts):
        raise ValueError(f"Expected X.Y.Z or X.Y.Z.0 version, got: {version}")
    return ".".join(str(int(p)) for p in parts)


def load_private_key(key_path: Path, passphrase: str | None = None):
    raw = key_path.read_bytes()
    pw = passphrase if passphrase is not None else os.environ.get("KIN_RELEASE_KEY_PASSPHRASE")
    if pw is not None:
        return serialization.load_pem_private_key(raw, password=pw.encode("utf-8") if pw else None)
    try:
        return serialization.load_pem_private_key(raw, password=None)
    except TypeError:
        entered = getpass.getpass(f"Passphrase for {key_path.name}: ")
        return serialization.load_pem_private_key(raw, password=entered.encode("utf-8"))


def load_public_key(source: Path):
    text = source.read_text(encoding="utf-8")
    if source.suffix.lower() == ".cs":
        m = re.search(r'PublicKeyPem\s*=\s*(?:"""\s*(.*?)\s*"""|@?"([^"]*)")', text, re.DOTALL)
        if not m:
            raise ValueError(f"Could not find PublicKeyPem in {source}")
        pem_text = (m.group(1) if m.group(1) is not None else m.group(2)).strip()
        if not pem_text:
            raise ValueError(f"PublicKeyPem is empty in {source}. Run keygen --embed first.")
        pem_bytes = pem_text.encode("ascii")
    else:
        pem_bytes = text.strip().encode("ascii")
    key = serialization.load_pem_public_key(pem_bytes)
    if not isinstance(key, ec.EllipticCurvePublicKey) or not isinstance(key.curve, ec.SECP256R1):
        raise ValueError("Expected an ECDSA P-256 (secp256r1) public key.")
    return key


def sign_file(
    key_path: Path,
    file_path: Path,
    product: str,
    version: str,
    passphrase: str | None = None,
) -> Path:
    norm_ver = normalize_version(version)
    priv = load_private_key(key_path, passphrase=passphrase)
    if not isinstance(priv, ec.EllipticCurvePrivateKey) or not isinstance(priv.curve, ec.SECP256R1):
        raise ValueError("Expected an ECDSA P-256 (secp256r1) private key.")
    digest = sha256_file(file_path)
    payload = canonical_payload(product, norm_ver, digest)
    sig_der = priv.sign(payload, ec.ECDSA(hashes.SHA256()))
    # Sanity-check against derived public key before writing.
    priv.public_key().verify(sig_der, payload, ec.ECDSA(hashes.SHA256()))
    sig_path = file_path.with_name(file_path.name + ".sig")
    sig_b64 = base64.b64encode(sig_der).decode("ascii")
    sig_path.write_text(f"{SIG_HEADER}\n{sig_b64}\n", encoding="ascii", newline="\n")
    return sig_path


def verify_file(pubkey_path: Path, file_path: Path, sig_path: Path, product: str, version: str) -> None:
    norm_ver = normalize_version(version)
    pub = load_public_key(pubkey_path)
    lines = [line.strip() for line in sig_path.read_text(encoding="utf-8").splitlines() if line.strip()]
    if len(lines) != 2 or lines[0] != SIG_HEADER:
        raise ValueError("Invalid signature file format.")
    sig_der = base64.b64decode(lines[1], validate=True)
    digest = sha256_file(file_path)
    payload = canonical_payload(product, norm_ver, digest)
    try:
        pub.verify(sig_der, payload, ec.ECDSA(hashes.SHA256()))
    except InvalidSignature as exc:
        raise ValueError("Signature verification failed.") from exc


def embed_public_key(pem_text: str) -> None:
    pem_clean = pem_text.strip()
    content = (
        "namespace KinBridge.Manager;\n\n"
        "internal static class ReleaseKey\n"
        "{\n"
        "    // Public ECDSA P-256 key (SubjectPublicKeyInfo PEM) used to verify unsigned\n"
        "    // CoreKin release updates. Safe to commit — NEVER commit the private key.\n"
        "    // Once KinBridge is signed with a publicly trusted Windows Authenticode certificate,\n"
        "    // GitHubUpdates.VerifyReleaseTrust automatically enforces Authenticode leaf-cert pinning instead.\n"
        '    internal const string PublicKeyPem = """\n'
        + "\n".join("        " + line for line in pem_clean.splitlines())
        + '\n        """;\n'
        "}\n"
    )
    RELEASE_KEY_CS.write_text(content, encoding="utf-8", newline="\n")


def cmd_keygen(args) -> int:
    out_path = args.out.expanduser().resolve()
    try:
        out_path.relative_to(REPO_ROOT)
    except ValueError:
        pass
    else:
        raise SystemExit(
            f"Refusing to write private key inside the repository ({REPO_ROOT}). "
            "Pick a folder outside the repo, e.g. %USERPROFILE%\\.corekin-keys\\kinbridge-release.pem"
        )
    if out_path.exists():
        raise SystemExit(f"Key file already exists: {out_path}. Refusing to overwrite.")

    pw = os.environ.get("KIN_RELEASE_KEY_PASSPHRASE")
    if pw is None and sys.stdin.isatty():
        entered = getpass.getpass("Optional passphrase for private key (Enter for none): ")
        if entered:
            confirm = getpass.getpass("Confirm passphrase: ")
            if entered != confirm:
                raise SystemExit("Passphrases did not match.")
        pw = entered
    encryption = (
        serialization.BestAvailableEncryption(pw.encode("utf-8"))
        if pw
        else serialization.NoEncryption()
    )

    priv = ec.generate_private_key(ec.SECP256R1())
    priv_pem = priv.private_bytes(
        encoding=serialization.Encoding.PEM,
        format=serialization.PrivateFormat.PKCS8,
        encryption_algorithm=encryption,
    )
    pub_pem = priv.public_key().public_bytes(
        encoding=serialization.Encoding.PEM,
        format=serialization.PublicFormat.SubjectPublicKeyInfo,
    ).decode("ascii")

    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_bytes(priv_pem)
    print(f"Private key saved OUTSIDE repo: {out_path}")
    print("Back it up safely. Never commit or upload it.\n")
    print(pub_pem.strip())
    if args.embed:
        embed_public_key(pub_pem)
        print(f"\nEmbedded public key into {RELEASE_KEY_CS}")
    return 0


def cmd_sign(args) -> int:
    sig_path = sign_file(args.key.expanduser(), args.file, args.product, args.version)
    print(f"Signed: {sig_path}")
    return 0


def cmd_verify(args) -> int:
    verify_file(args.pubkey, args.file, args.sig, args.product, args.version)
    print("Signature valid.")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="CoreKin ECDSA P-256 release signing helper")
    sub = parser.add_subparsers(dest="command", required=True)

    p_gen = sub.add_parser("keygen", help="Generate a new ECDSA P-256 release signing key outside the repo")
    p_gen.add_argument("--out", type=Path, required=True, help="Output path for private key PEM (outside repo)")
    p_gen.add_argument("--embed", action="store_true", help="Embed the public key into src/KinBridge.App/ReleaseKey.cs")
    p_gen.set_defaults(func=cmd_keygen)

    p_sign = sub.add_parser("sign", help="Sign a compiled setup EXE and write <file>.sig")
    p_sign.add_argument("--key", type=Path, required=True)
    p_sign.add_argument("--file", type=Path, required=True)
    p_sign.add_argument("--product", required=True)
    p_sign.add_argument("--version", required=True)
    p_sign.set_defaults(func=cmd_sign)

    p_ver = sub.add_parser("verify", help="Verify a setup EXE against its .sig and public key (.pem or ReleaseKey.cs)")
    p_ver.add_argument("--pubkey", type=Path, required=True)
    p_ver.add_argument("--file", type=Path, required=True)
    p_ver.add_argument("--sig", type=Path, required=True)
    p_ver.add_argument("--product", required=True)
    p_ver.add_argument("--version", required=True)
    p_ver.set_defaults(func=cmd_verify)

    args = parser.parse_args()
    return args.func(args)


if __name__ == "__main__":
    raise SystemExit(main())
