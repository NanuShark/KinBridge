"""Build Windows x64 installers, standalone ZIPs and the internal portable manager."""
import argparse
import release_sig
from signing import Signer
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from zipfile import ZipFile, ZIP_DEFLATED

ROOT = Path(__file__).resolve().parents[1]
ART = ROOT / "artifacts"
ISCC = shutil.which("iscc") or next((p / "Inno Setup 6" / "ISCC.exe"
    for p in (Path(os.environ["LOCALAPPDATA"]) / "Programs", Path(os.environ["ProgramFiles(x86)"]))
    if (p / "Inno Setup 6" / "ISCC.exe").exists()), None)
NAMES = ("KinBar", "KinDeck", "KinBridge")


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


def compile_setup(name, payload, output, smoke=False, standalone=False, signer=None):
    output.mkdir(parents=True, exist_ok=True)
    if name != "KinBridge":
        (output / (name + ".marker")).write_text(name, encoding="ascii")
    run(ISCC, "/Q", "/DProduct=" + name, f"/DPayload={payload}", f"/DDestination={output}",
        *(signer.inno_options() if signer else []),
        *(["/DStandalone"] if standalone else []),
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


def smoke_test(name, payload, work, standalone=False):
    # Separate AppId, no Installed Apps registration and no real Start menu writes.
    test = work / ("standalone-test" if standalone else "managed-test")
    setup = compile_setup(name, payload, test, True, standalone)
    target = test / name
    switches = ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"]
    run(setup, *switches, f"/DIR={target}")
    if not (target / "TestStart" / (name + ".lnk")).exists():
        raise RuntimeError("Missing shortcut for " + name)
    if name == "KinBridge":
        run(target / "KinBridge.App.exe", "--verify")
        run(target / "KinBridge.App.exe", "--verify-ui")
    else:
        marker = ".standalone-install" if standalone else ".kinbridge-install"
        markers = list(target.glob(".*-install"))
        if markers != [target / marker] or markers[0].read_text() != name:
            raise RuntimeError("Incorrect installation type for " + name)
        if not (target / (name + ".App.exe")).is_file() or (target / "KinBridge.App.exe").exists():
            raise RuntimeError("Unexpected application payload")
    run(target / "unins000.exe", *switches)
    if (target / (name + ".App.exe")).exists():
        raise RuntimeError("Uninstall did not remove " + name)
    print(name, "standalone" if standalone else "managed", "setup and uninstall passed", flush=True)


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


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--copilot-runtime", type=Path, help="Existing matching win-x64/native directory")
    parser.add_argument("--smoke", action="store_true")
    parser.add_argument("--standalone-only", action="store_true", help="Build the four standalone GitHub assets only")
    parser.add_argument("--release-key", type=Path, default=Path(os.environ["KIN_RELEASE_KEY_PATH"]) if os.environ.get("KIN_RELEASE_KEY_PATH") else None,
                        help="Path to offline ECDSA P-256 private key PEM for signing unsigned release updates (.sig)")
    signing = parser.add_mutually_exclusive_group()
    signing.add_argument("--test-sign", action="store_true", help="Create an isolated, untrusted local test build")
    signing.add_argument("--sign", action="store_true", help="Sign and verify Windows releases in artifacts/signed")
    args = parser.parse_args()
    if args.test_sign:
        from testcert import temporary_signer
        with temporary_signer() as signer:
            build(args, signer, ART / "test-only")
    else:
        build(args, Signer() if args.sign else None, ART / "signed" if args.sign else ART)


def build(args, signer, destination):
    if not ISCC:
        raise SystemExit("Install Inno Setup 6 first.")
    destination.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="KinBridge-build-", dir=ART) as directory:
        work = Path(directory)
        installers = work / "installers"
        products = NAMES[:2] if args.standalone_only else NAMES
        for name in products:
            print("Building", name, flush=True)
            payload = work / name
            publish(name, payload, args.copilot_runtime)
            if signer:
                for binary in (name + ".App.exe", name + ".App.dll", "KinBridge.dll",
                               "KinBar.Core.dll", "CoreKin.UI.Tokens.dll"):
                    if (payload / binary).is_file():
                        signer.sign(payload / binary)
            if name == "KinBridge":
                packages = payload / "Packages"
                packages.mkdir()
                for app in NAMES[:2]:
                    shutil.copy2(installers / (app + "-Setup.exe"), packages)
                    if (installers / (app + "-Setup.exe.sig")).is_file():
                        shutil.copy2(installers / (app + "-Setup.exe.sig"), packages)
                # Validate real installer metadata before packaging the outer setup.
                run(payload / "KinBridge.App.exe", "--verify")
            archive(payload, work / (name + "-Portable.zip"))
            if name != "KinBridge":
                setup = compile_setup(name, payload, work / "standalone", standalone=True, signer=signer)
                if args.release_key:
                    sign_release_setup(args.release_key.expanduser(), setup, name)
                if args.smoke:
                    smoke_test(name, payload, work, standalone=True)
            if not args.standalone_only:
                setup = compile_setup(name, payload, installers, signer=signer)
                if args.release_key:
                    sign_release_setup(args.release_key.expanduser(), setup, name)
                if args.smoke:
                    smoke_test(name, payload, work)
        for name in products:
            file = name + "-Portable.zip"
            release(work / file, destination / file)
            file = name + "-Setup.exe"
            src_dir = installers if name == "KinBridge" else work / "standalone"
            release(src_dir / file, destination / file)
            print("Ready:", destination / file, flush=True)
            sig_file = src_dir / (file + ".sig")
            if sig_file.is_file():
                release(sig_file, destination / (file + ".sig"))
                print("Ready:", destination / (file + ".sig"), flush=True)


if __name__ == "__main__":
    main()

