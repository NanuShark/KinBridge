"""Optional Authenticode signing for CoreKin's Windows packages."""
import os
from pathlib import Path
import re
import shutil
import subprocess


class Signer:
    def __init__(self):
        sdk = Path(os.environ["ProgramFiles(x86)"]) / "Windows Kits/10/bin"
        candidates = sorted(sdk.glob("10.*/x64/signtool.exe"),
                            key=lambda p: tuple(map(int, p.parents[1].name.split("."))))
        self.tool = str(candidates[-1]) if candidates else shutil.which("signtool.exe")
        if not self.tool:
            raise SystemExit("Install SignTool from the Windows SDK.")
        thumb = os.environ.get("KIN_SIGN_THUMBPRINT", "").replace(" ", "")
        if not re.fullmatch("[a-fA-F0-9]{40}", thumb):
            raise SystemExit("Set KIN_SIGN_THUMBPRINT to one CurrentUser/My code signing certificate thumbprint.")
        server = os.environ.get("KIN_TIMESTAMP_URL", "")
        if not re.fullmatch(r"https?://[a-zA-Z0-9.-]+(?::[0-9]+)?(?:/[\w./~-]*)?", server):
            raise SystemExit("Set KIN_TIMESTAMP_URL to your certificate provider's RFC 3161 timestamp URL.")
        # /sha1 identifies the certificate. Both digests use SHA-256.
        self.args = ["sign", "/sha1", thumb, "/fd", "SHA256", "/tr", server, "/td", "SHA256"]

    def verify(self, path):
        subprocess.run([self.tool, "verify", "/pa", "/all", "/tw", str(path)], check=True)

    def sign(self, path):
        subprocess.run([self.tool, *self.args, str(path)], check=True)
        self.verify(path)

    def inno_options(self):
        # ISCC expands $q to a quote and $f to the quoted input filename.
        command = "$q" + self.tool + "$q " + " ".join(self.args) + " $f"
        return ["/DSignRelease", "/Scorekin=" + command]

