"""Build Windows x64 installers, standalone ZIPs and the internal portable manager."""
import argparse
import hashlib
import release_sig
from signing import Signer
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import urllib.error
import urllib.request
from zipfile import ZipFile, ZIP_DEFLATED

ROOT = Path(__file__).resolve().parents[1]
ART = ROOT / "artifacts"
ISCC = shutil.which("iscc") or next((p / "Inno Setup 6" / "ISCC.exe"
    for p in (Path(os.environ["LOCALAPPDATA"]) / "Programs", Path(os.environ["ProgramFiles(x86)"]))
    if (p / "Inno Setup 6" / "ISCC.exe").exists()), None)
APPS = ("KinBar", "KinDeck", "KinPulse")
NAMES = (*APPS, "KinBridge")
PAWNIO_VERSION = "2.2.0"
PAWNIO_SHA256 = "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032"
PAWNIO_URLS = (
    f"https://github.com/namazso/PawnIO.Setup/releases/download/{PAWNIO_VERSION}/PawnIO_setup.exe",
    f"https://github.com/namazso/PawnIO.Setup/releases/download/v{PAWNIO_VERSION}/PawnIO_setup.exe",
)
PAWNIO_CACHE = ART / "redist" / f"PawnIO_setup-{PAWNIO_VERSION}.exe"


def run(*cmd):
    subprocess.run([str(s) for s in cmd], cwd=ROOT, check=True)


def publish(name, folder, cached):
    opts = ["-p:NuGetAudit=false", "-p:Optimize=true", "-p:DebugType=None"]
    if cached:
        opts.append("-p:CopilotSkipCliDownload=true")
    run("dotnet", "publish", ROOT / "src" / (name + ".App"), "-c", "SetupRelease",
        "-r", "win-x64", "--self-contained", "true", "-o", folder, "-v:q", *opts)
    if cached and name == "KinBar":
        if not (cached / "copilot_runtime.dll").is_file():
            raise FileNotFoundError("Expected a complete cached Copilot native runtime")
        shutil.copytree(cached, folder / "runtimes/win-x64/native", dirs_exist_ok=True)


def compile_setup(name, payload, output, smoke=False, signer=None):
    output.mkdir(parents=True, exist_ok=True)
    if name != "KinBridge":
        (output / (name + ".marker")).write_text(name, encoding="ascii")
    run(ISCC, "/Q", "/DProduct=" + name, f"/DPayload={payload}", f"/DDestination={output}",
        *(signer.inno_options() if signer else []),
        *(["/DSmoke"] if smoke else []), ROOT / "tools/KinBridge.iss")
    setup = output / (name + "-Setup.exe")
    if signer:
        signer.verify(setup)
    return setup


def archive(folder, target):
    with ZipFile(target, "w", compression=ZIP_DEFLATED, compresslevel=2) as archive:
        for item in folder.rglob("*"):
            if item.is_file():
                archive.write(item, item.relative_to(folder))


def smoke_test(name, payload, work):
    # Separate AppId, no Installed Apps registration and no real Start menu writes.
    test = work / "smoke-test"
    setup = compile_setup(name, payload, test, smoke=True)
    target = test / name
    switches = ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"]
    run(setup, *switches, f"/DIR={target}")
    if not (target / "TestStart" / (name + ".lnk")).exists():
        raise RuntimeError("Missing shortcut for " + name)
    if name == "KinBridge":
        run(target / "KinBridge.App.exe", "--verify")
        run(target / "KinBridge.App.exe", "--verify-ui")
    else:
        markers = list(target.glob(".*-install"))
        if markers != [target / ".corekin-install"] or markers[0].read_text() != name:
            raise RuntimeError("Incorrect installation marker for " + name)
        if not (target / (name + ".App.exe")).is_file() or (target / "KinBridge.App.exe").exists():
            raise RuntimeError("Unexpected application payload")
        if name == "KinPulse" and not (target / "redist" / "PawnIO_setup.exe").is_file():
            raise RuntimeError("Missing bundled PawnIO_setup.exe for KinPulse")
    run(target / "unins000.exe", *switches)
    if (target / (name + ".App.exe")).exists():
        raise RuntimeError("Uninstall did not remove " + name)
    print(name, "setup and uninstall passed", flush=True)


def release(source, target):
    # A Windows temporary directory has a restricted ACL. Create each final file
    # in the output folder so it inherits the same access as other artifacts.
    with tempfile.NamedTemporaryFile(dir=target.parent, delete=False) as out:
        staged = Path(out.name)
    try:
        shutil.copyfile(source, staged)
        staged.replace(target)
    finally:
        staged.unlink(missing_ok=True)


def get_file_version(path: Path) -> str:
    shell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    result = subprocess.run(
        [str(shell), "-NoProfile", "-NonInteractive", "-Command",
         "(Get-Item -LiteralPath $env:KIN_VER_FILE).VersionInfo.FileVersion"],
        env={**os.environ, "KIN_VER_FILE": str(path)},
        check=True, capture_output=True, text=True,
    )
    return result.stdout.strip()


def sign_release_setup(release_key: Path, setup_path: Path, product: str) -> Path:
    version = get_file_version(setup_path)
    sig_path = release_sig.sign_file(release_key, setup_path, product, version)
    # Fail immediately if the signing key does not match ReleaseKey.cs.
    release_sig.verify_file(release_sig.RELEASE_KEY_CS, setup_path, sig_path, product, version)
    return sig_path


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def verify_authenticode_valid(path: Path) -> None:
    shell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    result = subprocess.run(
        [str(shell), "-NoProfile", "-NonInteractive", "-Command",
         "(Get-AuthenticodeSignature -LiteralPath $env:KIN_SIG_FILE).Status"],
        env={**os.environ, "KIN_SIG_FILE": str(path)},
        check=True, capture_output=True, text=True,
    )
    status = result.stdout.strip()
    if status != "Valid":
        raise SystemExit(f"PawnIO_setup.exe Authenticode verification failed (status: {status}).")


def ensure_pawnio_setup(explicit_path: Path | None) -> Path:
    if explicit_path is not None:
        candidate = explicit_path.expanduser().resolve()
        if not candidate.is_file():
            raise SystemExit(f"--pawnio-setup file not found: {candidate}")
        actual = sha256_file(candidate)
        if actual.lower() != PAWNIO_SHA256.lower():
            raise SystemExit(
                f"PawnIO_setup.exe SHA-256 mismatch for {candidate}: expected {PAWNIO_SHA256}, got {actual}."
            )
        verify_authenticode_valid(candidate)
        return candidate

    if PAWNIO_CACHE.is_file() and sha256_file(PAWNIO_CACHE).lower() == PAWNIO_SHA256.lower():
        return PAWNIO_CACHE

    PAWNIO_CACHE.parent.mkdir(parents=True, exist_ok=True)
    last_error = None
    for url in PAWNIO_URLS:
        print(f"Downloading PawnIO_setup.exe v{PAWNIO_VERSION} from {url}", flush=True)
        with tempfile.NamedTemporaryFile(dir=PAWNIO_CACHE.parent, delete=False) as tmp:
            staged = Path(tmp.name)
        try:
            req = urllib.request.Request(url, headers={"User-Agent": "KinBridge-Build/1.0"})
            with urllib.request.urlopen(req, timeout=60) as resp, staged.open("wb") as out:
                shutil.copyfileobj(resp, out)
            actual = sha256_file(staged)
            if actual.lower() != PAWNIO_SHA256.lower():
                raise RuntimeError(f"SHA-256 mismatch: expected {PAWNIO_SHA256}, got {actual}")
            verify_authenticode_valid(staged)
            staged.replace(PAWNIO_CACHE)
            return PAWNIO_CACHE
        except (urllib.error.URLError, OSError, RuntimeError, subprocess.CalledProcessError) as exc:
            last_error = exc
            staged.unlink(missing_ok=True)

    raise SystemExit(
        f"Failed to download and verify official PawnIO_setup.exe v{PAWNIO_VERSION}: {last_error}. "
        f"Supply it manually with --pawnio-setup <path>."
    )


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--copilot-runtime", type=Path, help="Existing matching win-x64/native directory")
    parser.add_argument("--pawnio-setup", type=Path, default=None,
                        help="Path to official PawnIO_setup.exe v2.2.0 (otherwise downloaded and verified automatically)")
    parser.add_argument("--smoke", action="store_true")
    parser.add_argument("--standalone-only", action="store_true", help="Alias for --only KinBar,KinDeck,KinPulse")
    parser.add_argument("--only", type=str, default=None,
                        help="Build only selected comma-separated products (e.g. KinBar, KinDeck, KinPulse, or KinBar,KinDeck,KinPulse)")
    parser.add_argument("--release-key", type=Path, default=Path(os.environ["KIN_RELEASE_KEY_PATH"]) if os.environ.get("KIN_RELEASE_KEY_PATH") else None,
                        help="Path to offline ECDSA P-256 private key PEM for signing unsigned release updates (.sig)")
    signing = parser.add_mutually_exclusive_group()
    signing.add_argument("--test-sign", action="store_true", help="Create an isolated, untrusted local test build")
    signing.add_argument("--sign", action="store_true", help="Sign and verify Windows releases in artifacts/signed")
    args = parser.parse_args()
    if args.test_sign:
        from testcert import temporary_signer
        # Never sign untrusted local test builds with a production release key.
        args.release_key = None
        with temporary_signer() as signer:
            build(args, signer, ART / "test-only")
    else:
        build(args, Signer() if args.sign else None, ART / "signed" if args.sign else ART)


def resolve_products(args):
    if args.only:
        requested = [part.strip() for part in args.only.split(",") if part.strip()]
        canonical = {name.lower(): name for name in NAMES}
        invalid = [item for item in requested if item.lower() not in canonical]
        if invalid:
            raise SystemExit(f"Unknown product(s) in --only: {', '.join(invalid)}. Valid values: {', '.join(NAMES)}.")
        picked = {canonical[item.lower()] for item in requested}
        return tuple(name for name in NAMES if name in picked)
    if args.standalone_only:
        return APPS
    return NAMES


def build(args, signer, destination):
    if not ISCC:
        raise SystemExit("Install Inno Setup 6 first.")
    destination.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="KinBridge-build-", dir=ART) as directory:
        work = Path(directory)
        installers = work / "installers"
        products = resolve_products(args)
        for name in products:
            print("Building", name, flush=True)
            payload = work / name
            publish(name, payload, args.copilot_runtime)
            if name == "KinPulse":
                redist = payload / "redist"
                redist.mkdir(parents=True, exist_ok=True)
                shutil.copy2(ensure_pawnio_setup(args.pawnio_setup), redist / "PawnIO_setup.exe")
            if signer:
                for binary in (name + ".App.exe", name + ".App.dll", "KinBridge.dll",
                               "KinBar.Core.dll", "CoreKin.UI.Tokens.dll"):
                    if (payload / binary).is_file():
                        signer.sign(payload / binary)
            if name == "KinBridge":
                packages = payload / "Packages"
                packages.mkdir()
                for app in APPS:
                    src_exe = installers / (app + "-Setup.exe")
                    if not src_exe.is_file():
                        src_exe = destination / (app + "-Setup.exe")
                    if not src_exe.is_file():
                        raise SystemExit(
                            f"Missing {app}-Setup.exe to bundle inside KinBridge. Build {app} first or omit --only KinBridge."
                        )
                    shutil.copy2(src_exe, packages / (app + "-Setup.exe"))
                    src_sig = src_exe.with_suffix(src_exe.suffix + ".sig")
                    if src_sig.is_file():
                        shutil.copy2(src_sig, packages / (app + "-Setup.exe.sig"))
                    elif args.release_key and not signer:
                        raise SystemExit(
                            f"Missing release signature {src_sig.name} for bundled {app}-Setup.exe."
                        )
                # Validate real installer metadata before packaging the outer setup.
                run(payload / "KinBridge.App.exe", "--verify")
            archive(payload, work / (name + "-Portable.zip"))
            setup = compile_setup(name, payload, installers, signer=signer)
            if args.release_key:
                sign_release_setup(args.release_key.expanduser(), setup, name)
            if args.smoke:
                smoke_test(name, payload, work)
        for name in products:
            file = name + "-Portable.zip"
            release(work / file, destination / file)
            file = name + "-Setup.exe"
            release(installers / file, destination / file)
            print("Ready:", destination / file, flush=True)
            sig_file = installers / (file + ".sig")
            if sig_file.is_file():
                release(sig_file, destination / (file + ".sig"))
                print("Ready:", destination / (file + ".sig"), flush=True)


if __name__ == "__main__":
    main()

