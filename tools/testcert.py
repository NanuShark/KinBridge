"""A temporary test identity. Never added to Root or TrustedPublisher."""
from contextlib import contextmanager
import re
import subprocess
from pathlib import Path
import os
from signing import Signer


def powershell(script, **values):
    shell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    result = subprocess.run([shell, "-NoProfile", "-NonInteractive", "-Command",
                             "$ErrorActionPreference='Stop'; " + script],
                            env={**os.environ, **values}, check=True, capture_output=True, text=True)
    return result.stdout.strip()


class TestSigner(Signer):
    def __init__(self, thumb):
        self.thumb = thumb
        self.tool = str(max((Path(os.environ["ProgramFiles(x86)"]) / "Windows Kits/10/bin")
                            .glob("10.*/x64/signtool.exe"), key=lambda p: tuple(map(int, p.parents[1].name.split(".")))))
        self.args = ["sign", "/sha1", thumb, "/fd", "SHA256"]

    def verify(self, path):
        # An untrusted test chain is expected. Do not use this check for public builds.
        status = powershell(r"""
            $s = Get-AuthenticodeSignature -LiteralPath $env:KIN_TEST_FILE
            if ($s.SignerCertificate.Thumbprint -ne $env:KIN_TEST_ID) { throw 'Unexpected test identity' }
            [string]$s.Status
        """, KIN_TEST_FILE=str(path), KIN_TEST_ID=self.thumb)
        if status not in ("NotTrusted", "UnknownError"):
            raise RuntimeError(f"Unexpected test signature for {path}: {status}")


@contextmanager
def temporary_signer():
    thumb = powershell(r"""
        $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=CoreKin LOCAL TEST ONLY' -CertStoreLocation Cert:\CurrentUser\My -KeyExportPolicy NonExportable -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -NotAfter (Get-Date).AddDays(7)
        $cert.Thumbprint
    """)
    if not re.fullmatch("[A-F0-9]{40}", thumb):
        raise RuntimeError("No test certificate returned")
    try:
        yield TestSigner(thumb)
    finally:
        powershell(r"""
            $path = 'Cert:\CurrentUser\My\' + $env:KIN_TEST_ID
            $cert = Get-Item -LiteralPath $path
            if ($cert.Subject -ne 'CN=CoreKin LOCAL TEST ONLY') { throw 'Unexpected test identity' }
            Remove-Item -LiteralPath $path -DeleteKey
        """, KIN_TEST_ID=thumb)

