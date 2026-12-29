# Signing and publishing KinBridge for Windows

## Signing identity

Obtain a publicly trusted Windows code-signing certificate for the intended publisher. Follow the provider's setup instructions for the hardware token or signing service. This build supports a signing key exposed through the current user's Windows Personal certificate store. A cloud-only service that requires a separate SignTool plugin needs its own integration.

Install the Windows SDK SignTool component and Inno Setup 6. Run this in PowerShell to identify your certificate.

```powershell
Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
    Where-Object { $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date) } |
    Select-Object Subject, Thumbprint, NotAfter
```

Check the subject matches your publisher. Keep the private key and PIN with the signing provider. Never upload keys, PINs, certificate bundles or access tokens to this repository or a release.

## Build from the repository root

Replace the two placeholders using your certificate and the provider's RFC 3161 timestamp service.

```powershell
$env:KIN_SIGN_THUMBPRINT = '<40-character certificate thumbprint>'
$env:KIN_TIMESTAMP_URL = '<provider timestamp URL>'
python tools/build_setup.py --sign --smoke
if ($LASTEXITCODE -ne 0) { throw 'Build failed. Do not publish.' }
```

The build signs the CoreKin executables and DLLs before archiving them. Inno Setup signs the uninstallers and setup programs, including the two embedded installers before KinBridge bundles them. SignTool verifies the app binaries and setup EXEs with the Windows Authenticode policy and checks for timestamps. The certificate thumbprint selects the key. File and timestamp digests use SHA-256.

Only publish files from a successful run in `artifacts/signed`. ZIPs contain signed binaries. The ZIP container itself has no Authenticode signature. The smoke tests use separate unsigned test installers with isolated shortcuts.

```powershell
Get-ChildItem .\artifacts\signed\*-Setup.exe |
    Get-AuthenticodeSignature |
    Select-Object Path, Status, @{Name='Publisher';Expression={$_.SignerCertificate.Subject}}
```

Check every setup has status **Valid** and the intended publisher. Test on a clean Windows machine before publishing. Signing does not guarantee a warning-free first download.

## Publish one GitHub pre-release

1. Push the reviewed source and download pages to the repository. Keep the large release assets under the ignored `artifacts` directory.
2. [Draft a release](https://github.com/NanuShark/kinbridge/releases/new) using tag `v1.0.0-beta` on the reviewed commit. Select **Set as a pre-release**. For future versions, update the tag in the download pages and the displayed app versions together.
3. Attach exactly these files from `artifacts/signed` without renaming them.
   - `KinBridge-Setup.exe`
   - `KinBar-Setup.exe`
   - `KinBar-Portable.zip`
   - `KinDeck-Setup.exe`
   - `KinDeck-Portable.zip`
4. Keep KinBridge-Portable.zip internal. Publish the release, then follow the links in [Downloads](../downloads/) and verify the downloaded signatures.

## Update behaviour

When online update checks are enabled, installed copies of KinBridge query the `NanuShark/kinbridge` GitHub releases feed (at launch and every 12 hours), validate the asset host and exact byte length, verify the published SHA-256 digest, and require a valid Windows Authenticode signature matching the running KinBridge leaf certificate before staging an update to install on exit. Rotating the signing certificate requires a manual upgrade. Managed apps are updated from the installers bundled inside KinBridge when stopped. Portable copies can check for newer versions but do not auto-install. The public standalone EXEs have different install paths and ownership from the two managed installers. Do not substitute them for managed updates.

## References

- [Microsoft code signing options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)
- [Microsoft SignTool](https://learn.microsoft.com/en-us/windows/win32/seccrypto/signtool)
- [Inno Setup SignTool integration](https://jrsoftware.org/ishelp/topic_setup_signtool.htm)
- [Managing GitHub releases](https://docs.github.com/en/repositories/releasing-projects-on-github/managing-releases-in-a-repository)

