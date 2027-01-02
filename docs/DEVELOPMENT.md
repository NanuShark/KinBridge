# KinBridge Developer Guide

This document holds the technical architecture, build steps, verification commands, runtime internals, and security guarantees for **KinBridge**, **KinBar**, **KinDeck**, and **KinPulse**. For the user-facing overview, see the main [README](../README.md).

## Requirements

- Windows 10 (build 19041 or later) or Windows 11, x64
- .NET 11 SDK (WPF + WinForms desktop workloads)
- Python 3.10+ (for packaging and release signing scripts)
- Inno Setup 6 (for building Windows installers)
- Microsoft Edge WebView2 Runtime (used by KinBridge's manager UI)

## Solution Structure

- `src/CoreKin.UI.Tokens` — Shared theme presets (`ThemeManager`, `WallpaperAccentSampler`, glass XAML styles) used across KinBar and KinDeck.
- `src/KinBridge` — Shared IPC protocol (`KinBridgeNode`, named pipes with `PipeOptions.CurrentUserOnly`, shared theme sync and fence control payloads).
- `src/KinBridge.App` — WebView2 manager UI (`KinStudio`, live suite health, per-app GitHub update checks, SHA-256 + detached ECDSA `.sig` / Authenticode verifier).
- `src/KinBar.Core` — Documented Win32/DWM/AppBar/SMTC/PDH interop, models, JSON persistence, widget registry, taskbar pin importer, Start Menu indexer, in-memory clipboard history, hardware monitor, window tracker, fullscreen guard, and opt-in Corin bridge.
- `src/KinBar.App` — `LinkedDockWindow`, `CapsuleWindow`, `HoverDeckWindow`, `AppDrawerWindow`, `SettingsFlyoutWindow`, `SnapGlowWindow`, bar widgets, hover cards, system tray, and the Guardian taskbar recovery helper.
- `src/KinDeck.App` — Desktop fences, folder portals, right-click desktop drag marquee (`FenceMarqueeWindow`), auto-sort rules, and custom dark-glass tray menu.
- `src/KinPulse.App` — Minimal click-through gaming and telemetry HUD overlay, fullscreen game detector, global hotkeys, and optional signed PawnIO CPU temperature sensor bridge.
- `tests/KinBar.Verification` — Automated verification harness (769 checks) and `tests/Verify-TaskbarRecovery.ps1`.
- `tools/` — Inno Setup scripts (`KinBridge.iss`, etc.), `build_setup.py`, and `release_sig.py`.

## Build, Run & Verification

```powershell
dotnet restore KinBridge.sln
dotnet build KinBridge.sln -c Release --no-restore
dotnet run --project tests\KinBar.Verification\KinBar.Verification.csproj -c Release --no-build
.\src\KinBar.App\bin\Release\net11.0-windows10.0.19041.0\KinBar.App.exe
```

### Verification & Diagnostic Flags

- **KinBar verification suite:** `dotnet run --project tests\KinBar.Verification -c Release --no-build`
  - Append `-- --folio-themes` to run only Folio palette, opacity, resource, and JSON round-trip checks.
  - With KinBar closed, append `-- --window-actions` to exercise two temporary test windows.
  - `tests/Verify-TaskbarRecovery.ps1` requires a visible Windows taskbar and the Clock and Apps widgets enabled; it simulates mode switches and shell restart notifications without terminating Explorer.
- **KinBar CLI flags:**
  - `--setup` — Reopen the first-launch setup wizard.
  - `--setup-preview` — Run the setup test flow without an install button.
  - `--exit-after-ms=3500` — Smoke test with clean auto-exit.
- **KinBridge CLI flags:**
  - `--verify` — Verify packaged installer metadata.
  - `--verify-ui` — Exercise the WebView2 UI with sample data.
  - `--verify-updates` — Run update-feed parsing and trust-verification self-checks.

Note: A plain `dotnet build` of `KinBridge.App` compiles the manager UI only. Use `tools/build_setup.py` to bundle the app installers.

### Folio regression checks

From the repository root, render the review in a separate output directory after building Release.

```powershell
$verify = Resolve-Path tests/KinBar.Verification/bin/Release/net11.0-windows10.0.19041.0/KinBar.Verification.dll
New-Item -ItemType Directory -Path artifacts/folio-review -Force | Out-Null
Push-Location artifacts/folio-review
try { dotnet $verify --kinbar-review --render } finally { Pop-Location }
```

The review uses in-memory controls and captures the tray, grouped rail, settings window and centre states. Verify that the Prism slot precedes the launcher and status groups, Quick Controls move to the clock, and a return to the classic layout releases all grouped controls. The rail capture uses stand-ins for app and network data.

The grouped rail lives in `LinkedDockWindow.Folio.cs`. Recreate views when the grouping changes because the utility button, Quick Controls and tray expander change parents. Freeform and detached widgets retain their separate windows. Keep the 26 px Folio radius checks distinct from the classic 8 px token checks.

### Folio themes in KinStudio

KinStudio's Theme presets include **Folio Porcelain** (warm ivory with plum ink) and
**Folio Smoked Glass** (smoked plum with cream text and lime accents). They are separate
from the original Porcelain and Obsidian presets. Selecting either uses a 26 px KinBar
radius, 22 px fence radius, and Card Stack tabs; opacity defaults to 94% and 84% respectively.
Wallpaper reflections and circadian tint start disabled to preserve the reference colours.
These remain editable, and per-fence Appearance overrides still take precedence.

Both presets are shared through the existing KinStudio theme protocol. KinBar, KinDeck,
and KinPulse include the updated shared token library and native Folio UI designs
(Folio sparkline resource capsule, obsidian Prism pill, Folio KinDesk Overview,
seamless Folio fences with portal breadcrumbs and footers, and the Folio HUD with
per-metric readout toggles and inline alert strip).

## Building Windows Distributions & Releases

For public release signing and publishing steps, see [RELEASING.md](RELEASING.md).

Run from the repository root:

```powershell
python tools/build_setup.py --smoke
```

Smoke builds use isolated install folders and shortcuts with no Installed Apps registration. Use `--only KinBar`, `--only KinDeck`, `--only KinPulse`, or `--only KinBar,KinDeck,KinPulse` (alias `--standalone-only`) to rebuild and release individual apps without re-uploading `KinBridge-Setup.exe`, or pass `--release-key <path-to-pem>` to generate detached ECDSA `.sig` files alongside the installers.

| Output under `artifacts/` | Distribution |
| --- | --- |
| `KinBridge-Setup.exe` (+ `.sig`) | Public KinBridge installer bundling all three app installers |
| `KinBridge-Portable.zip` | Internal testing of the manager only |
| `KinBar-Setup.exe` (+ `.sig`) | Unified KinBar installer (works standalone and with KinBridge) |
| `KinBar-Portable.zip` | Standalone KinBar portable archive |
| `KinDeck-Setup.exe` (+ `.sig`) | Unified KinDeck installer (works standalone and with KinBridge) |
| `KinDeck-Portable.zip` | Standalone KinDeck portable archive |
| `KinPulse-Setup.exe` (+ `.sig`) | Unified KinPulse installer (works standalone and with KinBridge; bundles signed `PawnIO_setup.exe`) |
| `KinPulse-Portable.zip` | Standalone KinPulse portable archive |

## Install Paths, Updates & Runtime Internals

### Install & Data Locations

- **KinBridge:** `%LOCALAPPDATA%\Programs\KinBridge`
- **KinBar:** `%LOCALAPPDATA%\Programs\KinBar` (legacy `\KinBridge` and `\Standalone` installs migrate automatically on upgrade)
- **KinDeck:** `%LOCALAPPDATA%\Programs\KinDeck` (legacy `\KinBridge` and `\Standalone` installs migrate automatically on upgrade)
- **KinPulse:** `%LOCALAPPDATA%\Programs\KinPulse`
- **Preferences & shared themes:** `%LOCALAPPDATA%\CoreKin`

Each app runs one unified Inno Setup installer (`.corekin-install`), creates a Start Menu shortcut, and registers separately in **Settings → Apps → Installed apps**. Removing KinBridge leaves installed apps usable. Portable copies run from the extracted folder while still reading/writing preferences in the current Windows profile.

### Online Updates & Release Trust

When online checks are enabled, KinBridge queries the `CoreKin-Technologies/KinBridge` GitHub Releases feed for:

- **Suite releases:** `vX.Y.Z` / `vX.Y.Z-beta` tags (per-app versions parsed from `KinBar vX.Y.Z`, `KinDeck vX.Y.Z`, and `KinPulse vX.Y.Z` lines in the release body).
- **Single-app releases:** `kinbar-vX.Y.Z(-beta)` with `KinBar-Setup.exe` (+ `.sig`), `kindeck-vX.Y.Z(-beta)` with `KinDeck-Setup.exe` (+ `.sig`), or `kinpulse-vX.Y.Z(-beta)` with `KinPulse-Setup.exe` (+ `.sig`).

Downloaded installers are verified against their SHA-256 digest and either:

- A detached ECDSA P-256 `.sig` file verified against the embedded public key in `src/KinBridge.App/ReleaseKey.cs`, or
- Windows Authenticode publisher verification (automatically upgraded when installers are CA-signed).

Verified KinBridge updates stage to install on exit (and `--update-all` automatically updates KinBar and KinDeck right after restart). Single-app updates download and install directly through KinBridge without needing a 400 MB KinBridge rebuild.

### KinBar Taskbar Replacement & Guardian Helper

- Installed Windows builds default to Replacement mode on startup (`ReplaceTaskbarOnStartup` in `KinBarConfig`), configurable in **Settings → Taskbar Mode → Replace Windows taskbar on startup**. Portable copies default to Preview mode (`SafePreviewMode`).
- Replacement temporarily hides visible Explorer taskbars on all displays without modifying Explorer registry preferences or auto-hide settings.
- A background Guardian instance of `KinBar.App` runs during Replacement mode. If it cannot claim the `Ctrl+Alt+Shift+K` recovery hotkey, KinBar stays in Preview. Guardian restores marked taskbars if the main process exits or misses a 15-second heartbeat; the main process restores them if Guardian exits.
- If both processes are forcibly terminated together, relaunch KinBar to restore any remaining marked taskbars.
- Explorer's `TaskbarCreated` broadcast refreshes the dock, pin scan, and window list. Mixed-DPI multi-monitor setups and real Explorer restarts still require manual QA.

### Rendering, Pins, Telemetry & AI Monitor

- **Wallpapers & Glass:** Cached `32 × 24` wallpaper accent approximation with no screen capture. Different per-monitor wallpapers, tiled, or cropped images may differ from pixels directly behind the dock. High contrast, reduced motion, and software rendering flatten perspective and suppress animations.
- **Automatic Windows pins:** Polls Explorer's pin order and desktop shortcuts on startup and every 2 seconds (read-only; KinBar never writes to Windows pins). Local unpins persist until re-pinned in Windows. Browser app matching uses window titles and may miss custom titles.
- **Hardware Telemetry:** Shared 1-second background sample while monitoring is active. Hover graphs show the last 30 samples. GPU load tracks the busiest engine across adapters; VRAM reports total dedicated memory in use. Storage meters refresh every 15 seconds (amber ≥ 80%, red ≥ 90%).
- **AI Monitor:** Refreshes every 15 seconds using local Codex and Claude Code session logs, recent conversation files, and foreground tool hints (5-minute default inactivity timeout). Optional blended per-million-token rates provide rough daily estimates; recorded entries replace estimates for that day. Exchanges rates fetch public European Central Bank daily rates (cached 4 hours). No account sign-in or telemetry uploads.

## AV-Friendly Security & Privacy Architecture

- **Zero** DLL injection, `explorer.exe` patching, `Winlogon\Shell` edits, `WH_KEYBOARD_LL` / `SetWindowsHookEx` global hooks, or binary packers. KinBar and KinDeck use zero kernel drivers; KinPulse's optional CPU temperature bridge uses the signed, SHA-256-pinned PawnIO driver staged into `%ProgramFiles%\CoreKin\KinPulseSensor\`.
- **Local IPC isolation:** Named pipes use `PipeOptions.CurrentUserOnly`. The optional Corin bridge is OFF by default — no listener thread or pipe is created unless enabled.
- **In-memory clipboard privacy:** Uses `AddClipboardFormatListener` (`WM_CLIPBOARDUPDATE`), keeps at most 15 entries strictly in RAM (never written to disk), and honours `ExcludeClipboardContentFromMonitorProcessing` / `CanIncludeInClipboardHistory` so password managers are skipped. Only the optional retention preference is persisted.
- **No secrets in source:** Zero API keys, tokens, or credentials. See `.gitignore` for excluded patterns (`.env*`, `*secret*`, `*token*`, `*apikey*`, build outputs, local state) and [SECURITY.md](../SECURITY.md) for reporting vulnerabilities.

## Related Documentation

- [README.md](../README.md) — User-facing overview
- [ROADMAP.md](../ROADMAP.md) — Upcoming features and suite roadmap
- [RELEASING.md](RELEASING.md) — Signing and publishing GitHub pre-releases
- [SECURITY.md](../SECURITY.md) — Security guarantees and private disclosure
- [LICENSE](../LICENSE) — CoreKin Technologies Source-Available License
