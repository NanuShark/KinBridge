# Signing and publishing KinBridge for Windows

## Folio beta versions

| Product | Version | Pre-release tag |
| --- | --- | --- |
| KinBridge / KinStudio | 1.0.3 Beta | `v1.0.3-beta` |
| KinBar | 0.5.5 Beta | `kinbar-v0.5.5-beta` |
| KinDeck | 0.1.11 Beta | `kindeck-v0.1.11-beta` |
| KinPulse | 0.1.1 Beta | `kinpulse-v0.1.1-beta` |

Keep all releases marked **Pre-release**. The Folio designs and themes are now
implemented natively across KinBar (including KinDesk Overview), KinDeck, KinPulse,
and KinStudio. KinPulse's native FPS feed is not a release feature yet.
The download pages point to `v1.0.3-beta`. Verify all four installers, all four detached signatures and all three standalone archives against local SHA-256 digests before publishing the detached-signature prerelease. Check the public release tag against the release commit afterwards.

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

The build signs the CoreKin executables and DLLs before archiving them. Inno Setup signs the uninstallers and setup programs, including the three embedded installers before KinBridge bundles them. SignTool verifies the app binaries and setup EXEs with the Windows Authenticode policy and checks for timestamps. The certificate thumbprint selects the key. File and timestamp digests use SHA-256.

For Authenticode builds, publish only files from a successful run in `artifacts/signed`. For the detached-signature beta process, use the separate instructions below. ZIPs contain signed binaries. The ZIP container itself has no Authenticode signature. The smoke tests use separate unsigned test installers with isolated shortcuts.

```powershell
Get-ChildItem .\artifacts\signed\*-Setup.exe |
    Get-AuthenticodeSignature |
    Select-Object Path, Status, @{Name='Publisher';Expression={$_.SignerCertificate.Subject}}
```

Check every setup has status **Valid** and the intended publisher. Test on a clean Windows machine before publishing. Signing does not guarantee a warning-free first download.

## Publish one GitHub pre-release

1. Push the reviewed source and download pages to the repository. Keep the large release assets under the ignored `artifacts` directory.
2. [Draft a release](https://github.com/CoreKin-Technologies/KinBridge/releases/new) using tag `v1.0.3-beta` on the reviewed commit. Select **Set as a pre-release**. For future versions, update the tag in the download pages and the displayed app versions together.
3. For Authenticode releases, attach these files from `artifacts/signed`. For detached-signature betas, use the same seven files from `artifacts/` and the four corresponding `.exe.sig` files. Keep all filenames unchanged.
   - `KinBridge-Setup.exe`
   - `KinBar-Setup.exe`
   - `KinBar-Portable.zip`
   - `KinDeck-Setup.exe`
   - `KinDeck-Portable.zip`
   - `KinPulse-Setup.exe`
   - `KinPulse-Portable.zip`
4. Keep KinBridge-Portable.zip internal. Publish the release, then follow the links in [Downloads](../downloads/) and verify the downloaded signatures.

## Free ECDSA P-256 release signing (for unsigned beta auto-updates)

Until a publicly trusted Windows Authenticode certificate is configured, KinBridge can verify updates using a free detached ECDSA P-256 signature (`.sig`) against a public key embedded in `src/KinBridge.App/ReleaseKey.cs`.

1. **Generate your keypair once** (private key is stored **outside** the repository; the script refuses paths inside the repo):

   ```powershell
   python tools/release_sig.py keygen --out "$env:USERPROFILE\.corekin-keys\kinbridge-release.pem" --embed
   ```

   Back up that `.pem` file securely (e.g., encrypted password manager/offline drive). **Never commit or upload it.** Commit the updated `src/KinBridge.App/ReleaseKey.cs` (which contains only the public key).

2. **Build and sign the release `.sig` files:**

   ```powershell
   python tools/build_setup.py --release-key "$env:USERPROFILE\.corekin-keys\kinbridge-release.pem" --smoke
   ```

   This writes and self-verifies `KinBridge-Setup.exe.sig`, `KinBar-Setup.exe.sig`, `KinDeck-Setup.exe.sig`, and `KinPulse-Setup.exe.sig` in `artifacts/` (and embeds the managed app `.sig` files inside `KinBridge`'s `Packages/` folder).

   For **KinPulse**, `build_setup.py` automatically downloads, hash-verifies, and Authenticode-checks the official `PawnIO_setup.exe` (v2.2.0) and bundles it unmodified under `redist/PawnIO_setup.exe` (pass `--pawnio-setup <path>` to supply it offline).

3. **Attach the `.sig` files alongside the EXEs** on the GitHub Release without renaming them:
   - `KinBridge-Setup.exe` + `KinBridge-Setup.exe.sig`
   - `KinBar-Setup.exe` + `KinBar-Setup.exe.sig`
   - `KinDeck-Setup.exe` + `KinDeck-Setup.exe.sig`
   - `KinPulse-Setup.exe` + `KinPulse-Setup.exe.sig`
   - `KinBar-Portable.zip`, `KinDeck-Portable.zip`, and `KinPulse-Portable.zip`

## Shipping a single-app update (without rebuilding KinBridge)

To ship a patch for **KinBar**, **KinDeck**, or **KinPulse** alone:

```powershell
python tools/build_setup.py --only KinBar --release-key "$env:USERPROFILE\.corekin-keys\kinbridge-release.pem" --smoke
```

Publish a GitHub Release tagged **`kinbar-vX.Y.Z-beta`** (or `kindeck-vX.Y.Z-beta` / `kinpulse-vX.Y.Z-beta`, with **Pre-release** checked for `-beta` tags) and attach only:
- `KinBar-Setup.exe` + `KinBar-Setup.exe.sig`
- `KinBar-Portable.zip`

All installed copies of KinBridge detect, verify, and install the update directly—no 400 MB `KinBridge-Setup.exe` upload required.

## Update behaviour

When online update checks are enabled, installed copies of KinBridge query the `CoreKin-Technologies/KinBridge` GitHub releases feed (at launch and every 12 hours), validate the asset host and exact byte length, verify the published SHA-256 digest, and enforce publisher integrity before applying an update:

- **When KinBridge is Authenticode-signed:** requires a valid Windows Authenticode signature matching the running KinBridge leaf certificate (rotating the signing certificate requires a manual upgrade).
- **When KinBridge is unsigned (beta):** verifies the detached ECDSA P-256 `.sig` signature bound to `(product, version, sha256)` against the embedded public key in `src/KinBridge.App/ReleaseKey.cs`.

KinBar, KinDeck, and KinPulse share one unified installer (`.corekin-install`), so KinBridge can update them from either a single-app GitHub release or a full KinBridge suite release (with a single **Update all** action when multiple updates are ready). Portable copies can check for newer versions but do not auto-install.

## References

- [Microsoft code signing options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)
- [Microsoft SignTool](https://learn.microsoft.com/en-us/windows/win32/seccrypto/signtool)
- [Inno Setup SignTool integration](https://jrsoftware.org/ishelp/topic_setup_signtool.htm)
- [Managing GitHub releases](https://docs.github.com/en/repositories/releasing-projects-on-github/managing-releases-in-a-repository)

