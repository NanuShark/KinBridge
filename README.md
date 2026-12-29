# KinBridge v1.0.0 Beta

**[Windows downloads](downloads/)** · [KinBridge](downloads/KinBridge/) · [KinBar](downloads/KinBar/) · [KinDeck](downloads/KinDeck/)

Choose KinBridge to manage both apps, or open an app folder for its standalone installer and portable ZIP. The download links go live with the first GitHub pre-release.

### Beta notice, privacy & disclaimer

- **Early development:** KinBridge, KinBar, and KinDeck are in active early beta development and are not yet perfect. If you encounter any bugs, rough edges, or difficulties, please let us know by opening a GitHub Issue (for security concerns, follow [SECURITY.md](SECURITY.md) instead).
- **Unsigned beta & SmartScreen:** Beta installers do not yet carry a paid Windows Authenticode code-signing certificate, so Windows SmartScreen may flag them as an *"Unknown publisher"* (*More info → Run anyway*) on first download. The software contains no malware, adware, or spyware — every release is tested prior to publication with nothing out of the ordinary found, and the full source code plus release SHA-256 digests and detached ECDSA `.sig` verification files are published openly for inspection.
- **Privacy:** CoreKin Technologies does not collect, transmit, track, or sell any personal or private data. Settings and themes are stored locally in `%LOCALAPPDATA%\CoreKin`, and KinBar's clipboard history stays strictly in memory.
- **Disclaimer:** The software is provided **"as is"**, without warranty of any kind, under the [CoreKin Technologies Source-Available License](LICENSE). Use at your own discretion.

Run **KinBridge-Setup.exe** on Windows 10 (build 19041 or later) or Windows 11 x64. The installer includes the .NET desktop runtime. KinBridge also uses Microsoft Edge WebView2.

1. Install KinBridge for your Windows account. Launch it from Start.
2. Open **Setup guide** to preview and select KinBar, KinDeck or both.
3. Choose **Install selected**. Each app runs its own Windows installer, creates a Start menu shortcut and appears separately in **Settings → Apps → Installed apps**.
4. Launch the apps from **Applications** or Start. Exit old portable copies from the tray before installing.

KinBridge lives in `%LOCALAPPDATA%\Programs\KinBridge`. Managed apps use `%LOCALAPPDATA%\Programs\KinBar\KinBridge` and `%LOCALAPPDATA%\Programs\KinDeck\KinBridge`. Uninstalling KinBridge leaves these apps usable. Remove them separately through Windows or in KinBridge. Preferences and shared themes remain in `%LOCALAPPDATA%\CoreKin`.

KinStudio applies the shared theme to both apps. When online checks are enabled, KinBridge checks the `NanuShark/kinbridge` GitHub releases feed, verifies the downloaded installer's SHA-256 digest and Authenticode publisher certificate against the installed KinBridge, and stages verified updates to install on exit. Bundled installers update managed apps locally when stopped.

### Standalone GitHub downloads

For each app, offer the Setup EXE and Portable ZIP together. The EXE installs the app for the current user, adds a Start shortcut and registers an uninstaller in Windows Installed apps. No KinBridge installation is required. Installers use Inno Setup EXEs. KinBridge runs its own managed versions silently. Uninstall an installed copy before switching between standalone and managed installation.

### Building the Windows distribution

For public releases, follow the [signing and GitHub release guide](docs/RELEASING.md).

Use the .NET 11 SDK, Python 3.10+ and Inno Setup 6 on Windows. Run `python tools/build_setup.py --smoke` from the repository root. This publishes win-x64 builds and compiles individual setup programs for the manager to run. Smoke builds use isolated install folders and shortcuts with no Installed Apps registration.

| Output under `artifacts` | Distribution |
| --- | --- |
| `KinBridge-Setup.exe` | Public KinBridge installer with both managed app installers |
| `KinBridge-Portable.zip` | Internal testing of the manager |
| `KinBar-Setup.exe` and `KinDeck-Setup.exe` | Interactive standalone Windows installers |
| `KinBar-Portable.zip` and `KinDeck-Portable.zip` | Standalone downloads, separate from managed installation |

Use `python tools/build_setup.py --standalone-only --smoke` for just the four standalone assets.

Extract a ZIP in full before running its executable. Portable here means run from the extracted folder. Preferences still use the current Windows profile. A normal `dotnet build` of the manager compiles the UI only. Use the distribution script to include the installers. Run the packaged manager with `--verify` to check installer metadata or `--verify-ui` to exercise WebView2 with sample data.

# KinBar

### Your desktop. Your flow.

**A beautifully crafted Windows experience, built around you.**

![KinBar first launch with the Premium Glass preview](mockups/PremiumGlass.png)

New profiles start with [layout and theme setup](mockups/Choose.png). Fusion links islands, Floating uses Freeform, and Unified creates a single bar. Frost Blue and Neon Violet use Premium Glass accents. Choose **Run portable with defaults** to keep the Fusion and Premium Glass defaults and run from the extracted folder.

- **Temporary test** runs the live dock alongside the Windows taskbar. Minimize the test panel to explore. End the test or exit KinBar to discard profile changes. Actions in other apps, system controls and notes still take effect.
- **Complete install** is available directly or during the test. It saves the current profile, copies the package to `%LOCALAPPDATA%\Programs\KinBar\<build-id>` and adds KinBar to Start. It requires the .NET 11 Desktop Runtime. The current session continues from the extracted folder until exit.
- **Start with Windows** is optional. Enable it on the installation confirmation screen or in Control Center → System to run KinBar at sign-in. Windows Startup Apps can also block the launch. If using a portable copy, turn this off before moving the folder and enable it again from the new location.
- To remove this per-user installation, turn off **Start with Windows**, exit KinBar and delete its Start menu shortcut and installed build folder. Settings remain in `%LOCALAPPDATA%\CoreKin\KinBar`.

Exit any running instance first. Run `KinBar.App.exe --setup` to reopen setup or `KinBar.App.exe --setup-preview` for a test without an install button.

## KinBar v0.5.2 Fusion — by CoreKin Technologies

A lightweight, modular frosted-glass floating taskbar for Windows 11/10 built with **C# / .NET 11 (WPF + documented Win32/DWM/AppBar/SMTC/PDH APIs)**, framework-dependent.

## What changed in v0.5.2

- The app drawer, performance and clock panels face inward with more perspective towards the display edges. High contrast and software-only rendering keep panels flat. Click an island to keep its panel open. Click again to dismiss it.
- The far-right button beside the clock toggles Show Desktop (Win+D). The gear opens KinBar Control Center. The customizable utility button on the left wing of Main Center defaults to Clipboard; right-click it or use Control Center → Widgets to pick a preset or custom app/URI.
- Hover over a closed pin for its name. Running apps retain their live previews.
- Click or drag the media timeline to seek when the Windows media session supports it.
- The Codex estimate uses recorded decreases in a single reset period over 5–30 minutes. It needs recent local readings and changes with your pace.
- In Command Center → Clipboard, use × to remove one item or set automatic expiry after 15 minutes, one hour or 24 hours. The default keeps items in memory until exit, up to 15 entries. Only the retention preference is saved. Windows clipboard contents are unaffected.

## Fusion layouts

Open Control Center → Island Layout. Signature anchors Main Center to the selected screen midpoint with AI between App Drawer and Taskbar Apps on the left (3 vs. 3 balance). Balanced centres the complete group and allows moving Main Center. Freeform lets you drag each pill independently across screens and disables Unified. Unified combines the widgets on one rail. Separate islands support adjustable spacing, optional Main Center emphasis and inward wrapping on narrow displays.

Hover over an island and drag its grip along the row to reorder it. Drag away to detach it, or bring it back to the row to rejoin. Lock the layout to hide the grips. KinBar saves the layout, spacing, order and detached positions.

## Premium Glass

Open Control Center → Theme preset → Premium Glass. New profiles use this preset. Existing profiles keep their saved theme. Glass opacity ranges from 48% to 100%. Choose one of five accents, enable Windows light/dark matching, or switch off wallpaper reflections and pointer light independently. The dock uses per-pixel transparency for smooth corners. Native window previews still use Windows acrylic when available.

The linked dock and detached widgets use rounded glass ends, a static rim and a local pointer highlight. Reflections approximate the screen position on a cached 32 × 24 wallpaper image. No screen capture is used by the renderer. Different per-monitor wallpapers, tiled or cropped images may produce different colours than the pixels behind the dock.

App launch motion defaults to Spin. Pulse and Off are available in Settings. The cue runs once for up to 650 ms on a left-click launch of an idle pin. Switching to a running window skips it. Windows reduced motion suppresses launch animation, icon lift and pointer light.

## Quick start

Run `KinBar.App.exe` from the extracted package with the .NET 11 Windows Desktop Runtime installed. KinBar uses the signed-in user's permissions. It always starts in **Preview**, including when upgrading from the old AppBar Dock setting.

- Open **Settings → Taskbar Mode → Replacement** to temporarily hide visible Explorer taskbars on all displays. The linked dock stays on one selected display. Use **Move to next display** when another screen is connected. Detached widgets can occupy different monitors.
- Choose **Preview** or press **Ctrl+Alt+Shift+K** to restore Windows. Settings and Exit are also available from KinBar. The Windows tray is hidden along with Explorer's taskbar during replacement.
- A second, background instance of KinBar.App runs Guardian only during Replacement. If it cannot claim the recovery shortcut, KinBar stays in Preview. Guardian restores marked windows when the parent exits or fails to send a heartbeat for 15 seconds. The main instance restores them if the helper exits. Neither process changes Explorer's registry preferences or auto-hide setting.
- If both processes are forcibly terminated together, reopen KinBar to restore any remaining marked taskbars. This case cannot be recovered immediately by either terminated process.
- Explorer's TaskbarCreated broadcast refreshes the dock, pin scan and window list. The helper detects newly visible shell taskbars. Physical displays with mixed DPI and an actual Explorer process restart still need manual validation.

## Verification

Run `dotnet build KinBar.sln -c Release` and `dotnet run --project tests/KinBar.Verification -c Release --no-build` for the normal suite. With KinBar closed, use `dotnet run --project tests/KinBar.Verification -c Release --no-build -- --window-actions` for two temporary test windows. The optional `tests/Verify-TaskbarRecovery.ps1` needs a visible Windows taskbar and the Clock and Apps widgets enabled. It changes modes, simulates a shell restart notification, and stops its own helper and main test instances. It does not terminate Explorer.

## Highlights

- **Unified bar** — Linked widgets share a single translucent surface. Premium Glass rounds the dock ends separately from the native panel corners.
- **Magnetic Link & Unlink** — Hover over a widget edge to reveal its subtle drag grip. Drag horizontally to reorder, pull away (`> 36px`) to float as an independent mini-widget on any monitor, and drag back near the bar for a glowing **Snap-Glow** merge.
- **Automatic Windows pins** — KinBar checks Explorer’s pin order and desktop shortcuts on startup and every two seconds. Windows changes refresh the bar automatically. KinBar-only pins stay at the end when Windows changes its order. Local unpins persist until the app is removed and re-pinned in Windows. Local ordering lasts until the Windows pin list changes. KinBar never writes to Windows pins.
- **App controls** — Drag a pin onto another to reorder. Middle-click requests a new instance. Right-click for window selection, launch, pinning and close actions. Hover a window title in a group to see its DWM preview. Apps control whether they allow multiple instances. Browser app matching relies on the window title and may miss custom titles.

- **Customizable App Drawer** — Start Menu instant search, customizable pinned app grid (right-click any app to pin to Drawer or KinBar), and quick system actions (**Settings**, **Task Manager**, **Lock**, **Sleep**).
- **Universal Hover Popovers (Zero Flicker)** — 180ms hover-open / 260ms hover-close grace on every widget:
  - **Command Center** — Hover for an overview, click to keep it open, or select a tab. The centre pill gives media the full width during active and paused sessions. The overview includes a 25-minute focus timer, in-memory clipboard history and a Sticky Notes shortcut (with a separate Media shortcut for playback controls).
  - **Notifications**: Select the bell for recent KinBar alerts grouped by source. The inbox holds up to 50 items in memory. Quiet mode suppresses previews. Windows notifications open separately through the built-in Windows panel.
  - **Network**: The separate traffic pill shows upload and download rates. Hover for live charts, connection and IP details. Click for network shortcuts. The connection icon stays alongside volume and power in Quick Controls.

  - **Hardware Monitor Hover Card** — The bar and hover card share one background sample per second while monitoring is active. GPU load shows the busiest engine across adapters. VRAM shows total dedicated memory in use. Disk activity and throughput cover all physical drives. Hover graphs show the last 30 samples, with fixed percentage scales and auto-scaled rates, combined network traffic and VRAM.
  - **Clock Detail Card**: full date, ISO week number, timezone, and system uptime.
  - **App Preview Card**: full window title, state badge, Focus/Minimize, New Window, Pin/Unpin, Close.
  - **Corin Status Card** *(only when Corin is toggled ON)*: pipe status & 1-click Constellation pulse preview.
- **System telemetry** — In Control Center, choose Bar and Hover independently for CPU, RAM, GPU, dedicated VRAM, disk activity, reads, writes, and storage. With all bar readings hidden, hover over System to open the selected details. Disk shows average physical disk active time. Storage shows one usage meter per ready fixed drive, with amber from 80% and red from 90%. Hover shows volume labels, usage percentages, capacity and remaining space in GiB. Readings refresh every 15 seconds. A dash means a reading is unavailable.
- **Toggleable Widgets** — Show or hide `App Drawer`, `Taskbar Apps`, `Main Center`, `System Telemetry`, and `Clock` directly from Control Center.
- **Switchable Theme Token System (`CoreKin.UI.Tokens`)** — **Premium Glass** (default), **Frosted Obsidian**, **Studio / Mission Control** (monospace + live status dots + seconds), and **Adaptive Glass** (cached desktop wallpaper accent sampling). Shared token design ready for future **KinDeck** desktop fences.

## Strict AV-Friendly Security & Privacy Guarantees

- **Zero** DLL injection, `explorer.exe` patching, `Winlogon\Shell` edits, `WH_KEYBOARD_LL` / `SetWindowsHookEx` hooks, ring-0 kernel drivers, or binary packers.
- **Safe Preview Mode is ON by default** — floats cleanly above the work area without reserving AppBar space or modifying the Windows shell.
- **Opt-in Corin Bridge is OFF by default** — zero named pipes or listener threads unless toggled ON.
- **In-Memory Clipboard Privacy** — uses `AddClipboardFormatListener` (`WM_CLIPBOARDUPDATE`), stores at most 15 recent items strictly in RAM (never written to disk), and honors `ExcludeClipboardContentFromMonitorProcessing` / `CanIncludeInClipboardHistory` so password managers are skipped.
- **No Secrets in Source** — KinBar contains zero API keys, tokens, or credentials. See `.gitignore` for enforced exclusions covering `.env*`, `*secret*`, `*token*`, `*apikey*`, build outputs, and local state.

## Documentation

- See [LICENSE](LICENSE) for CoreKin Technologies Source-Available License terms and [SECURITY.md](SECURITY.md) for vulnerability reporting and security guarantees.
- See [ROADMAP.md](ROADMAP.md) for upcoming features including deferred **Business / IT Ops** widget packs and future **KinDeck** desktop fence integration.

## Solution Structure

- `src/CoreKin.UI.Tokens` — Shared theme presets, `ThemeManager`, `WallpaperAccentSampler`, and KinDeck-ready XAML glass styles.
- `src/KinBar.Core` — Documented Win32/DWM/PDH interop, models, JSON persistence, widget registry, taskbar importer, Start Menu indexer, clipboard history, hardware monitor, window tracker, fullscreen guard, SMTC media, AppBar, and opt-in Corin bridge.
- `src/KinBar.App` — Unified `LinkedDockWindow`, floating `CapsuleWindow`, `HoverDeckWindow`, `AppDrawerWindow`, `SettingsFlyoutWindow`, `SnapGlowWindow`, bar widgets, hover cards, and system tray.
- `tests/KinBar.Verification` — Zero-dependency automated verification harness.

## Build, Test & Run

```powershell
dotnet restore KinBar.sln
dotnet build KinBar.sln -c Release --no-restore
dotnet run --project tests\KinBar.Verification\KinBar.Verification.csproj -c Release --no-build
.\src\KinBar.App\bin\Release\net11.0-windows10.0.19041.0\KinBar.App.exe
```

Smoke test with clean auto-exit:

```powershell
.\src\KinBar.App\bin\Release\net11.0-windows10.0.19041.0\KinBar.App.exe --exit-after-ms=3500
```

## AI Monitor

Only recently active providers appear on the bar. KinBar checks local usage events, recent conversation files and foreground tools. These signals approximate activity and cannot identify every agent running inside a terminal. Hover over the icons to see detected tools. Select Details for the Usage and Spending tabs. Use Control Center > AI Monitor to hide the pill, adjust the inactivity delay (five minutes by default), or open the full dashboard when idle. Like other widgets, it can be detached and reordered.

- A dot marks token activity today. The Codex ring shows the lowest remaining unexpired allowance. Hover for individual reset times and graphs. Neutral rings indicate unavailable limits.
- KinBar reads local Codex and Claude Code session logs when the widget is enabled. The 15-second refresh counts reported tokens, including cached input. Recent sessions have token events in the past five minutes. Missing data is shown as a dash.
- For Codex or Claude Code, set an optional blended local currency rate per million tokens for a rough daily estimate. It does not reflect model-specific pricing or subscription fees.
- Select a provider and date to enter recorded spending in your Windows region currency. Save a blank entry to remove it. Recorded values replace estimates for that provider and day. Only recorded values count toward the chart, seven-day and calendar-month totals, and budget warning. A zero budget disables warnings.
- The dashboard fetches the public European Central Bank daily exchange rates, cached for four hours. Legacy USD amounts use the dated reference rate. Native amounts remain in the currency entered. If rates are unavailable, only local entries appear.
- Provider links open in the default browser. Open appears for an exact matching Start Menu shortcut. KinBar does not sign into billing accounts or send session data to providers.

### Optional quota sources

AI Monitor checks detected tools on startup and every five minutes while enabled. Refresh in Details requests a new check. An expired reading is excluded from the ring. Missing reset times stay unknown.

- Antigravity uses the installed Windows CLI at `%USERPROFILE%\.gemini\bin\agy.exe usage --json` and keeps each model group's limits separate.
- GitHub Copilot uses the official GitHub Copilot SDK and its bundled runtime to read account quotas. The first build downloads the pinned runtime. If prompted, run `copilot login` in a terminal and click Refresh. KinBar does not send a chat prompt.
- Claude Code can publish its status line limits to KinBar. If you want this integration, configure Claude Code's statusLine command to run `node "<path-to-KinBridge>\tools\ClaudeStatusLine.cjs"` (adjust for your checkout). This replaces the displayed status line, so keep your current setup if you already use a custom status line. The script saves only usage percentages and reset times to `%LOCALAPPDATA%\CoreKin\KinBar\claude-limits.json`. The Claude Code process or installation must also be detected.
