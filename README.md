# KinBridge v1.0.3 Beta

**[Windows downloads](downloads/)** · [KinBridge](downloads/KinBridge/) · [KinBar](downloads/KinBar/) · [KinDeck](downloads/KinDeck/) · [KinPulse](downloads/KinPulse/)

A modern, customisable desktop suite for Windows 10 and 11. Install **KinBridge** to manage all four apps and customise your look in one place, or download **KinBar**, **KinDeck**, and **KinPulse** on their own.

## Meet the Suite

- **KinBridge v1.0.3 Beta** — The home hub for installing, updating, backing up, and customising the suite with **KinStudio**.
- **KinBar v0.5.5 Beta** — A clean, frosted-glass floating taskbar with flexible layouts, Dynamic Center, live hover cards, media controls, and a customisable App Drawer.
- **KinDeck v0.1.11 Beta** — Organise your desktop icons into clean **Fences** and live **Folder Portals** with optional auto-sort rules.
- **KinPulse v0.1.1 Beta** — A lightweight, click-through gaming and telemetry HUD overlay for CPU, GPU, RAM, and temperatures with fullscreen game detection and optional signed PawnIO CPU temperature monitoring.

![KinBar first launch with the Premium Glass preview](mockups/PremiumGlass.png)

## Getting Started

1. Download and run **KinBridge-Setup.exe** on Windows 10 or Windows 11 (64-bit).
2. Open **KinBridge** from the Start menu and use the **Setup guide** to pick **KinBar**, **KinDeck**, **KinPulse**, or any combination.
3. Click **Install selected**. Each app appears in your Start menu and in **Settings → Apps → Installed apps**.

Prefer to try one app by itself? **KinBar**, **KinDeck**, and **KinPulse** also offer standalone installers and portable ZIP downloads under [Windows downloads](downloads/). Removing KinBridge keeps your installed apps working.

## Try Folio

Open **KinBar → Settings → Appearance** and choose **Folio Porcelain** or **Folio Smoked Glass**. You can also apply either preset from KinStudio. Existing profiles keep their preferences until you select a finish. For a freeform desktop, switch on **Folio groups** in KinBar to return to the grouped rail.

Prism opens on the left. The launcher and pinned apps share a pill, and Quick Controls sit with the clock. Choose **Compact Folio** for a smaller bar, or switch off **Folio groups** to return to the previous layout. **Tray icon** controls the icon, left-click action and shortcuts. Right-click always opens the menu.

![KinBar Appearance settings with Folio Porcelain](docs/previews/FolioSettings.png)

See the [Folio guide](docs/FOLIO.md) for automatic widgets and companion settings.

## What's New in v1.0.3 Beta

> **Upgrading from v1.0.2 Beta or earlier:** Because the repository moved to `CoreKin-Technologies/KinBridge`, automatic in-place updates from `v1.0.2-beta` or older cannot follow GitHub's repository redirect. Download and run `KinBridge-Setup.exe` from `v1.0.3-beta` manually once to resume automatic update checks.

### KinBridge v1.0.3 Beta & KinStudio
- **Standalone branding & grouped navigation:** Refreshed app icons, tray controls, and Overview / Applications / Updates / Diagnostics / Settings / Setup / KinStudio pages.
- **Live Windows wallpaper preview in KinStudio:** Opens on your current Windows wallpaper or desktop colour with before/after comparison, Revert, and two sample backgrounds.
- **Six signature glass finishes & Folio themes:** Added **Black Pearl**, **Champagne**, **Glacier**, **Graphite**, **Porcelain**, and **Midnight**, plus **Folio Porcelain** and **Folio Smoked Glass** presets paired with the native Folio UI designs across KinBar, KinDeck, KinPulse, and KinStudio.
- **Suite Backup & Restore, staggered startup & power controls:** Export/restore settings as `.zip` archives, enable coordinated staggered startup and system tray mode, and toggle battery-saver, gaming, and low-memory profiles suite-wide.
- **Diagnostics & taskbar recovery:** Shows live app connection status, per-process pings, expandable technical logs, and one-click Windows taskbar recovery.

### KinBar v0.5.5 Beta
- **Dynamic Center & command rail:** Redesigned command rail (`Music`, `Focus`, `Clips`, `Alerts`) with Home via the logo and a configurable utility slot beside it (including Notes, KinDesk, Focus, Sticky Notes, Task Manager, or custom actions).
- **Silk motion transitions:** Smooth clip/translate openings, crisp fades, zero text scaling, mid-dismissal reversal, and automatic reduced-motion / high-contrast fallback.
- **Folio taskbar & KinDesk Overview:** 52px rounded Folio capsules, sparkline resource meters (CPU, RAM, GPU) with slim drive bars, obsidian Prism pill, and a redesigned editorial KinDesk Overview with an Ivory Essentials card, 2-column live window thumbnails, and a lime Focus intention card.
- **Signature finishes & media artwork tinting:** Support for the six new glass finishes and Folio themes with WCAG-checked contrast and optional album-artwork tinting.
- **Combined notifications (opt-in):** Merged Kin + Windows notification history with `All` / `Kin` / `Windows` filters, `Hide details` toggle, deduplication, and explicit Denied / Unavailable fallback cards.
- **Clock & interactive calendar:** Month grid adapting to your local date format and week start, keyboard navigation, midnight/year rollover, and local reminders.
- **Status pills & Quick Controls:** Opt-in Bluetooth **Devices** battery pill, Network session totals, Weather offline Retry, and audio output device selection alongside the per-app mixer.
- **Drawer, Home Overview & tray polish:** Explicit empty/unavailable states, live asynchronous Start-menu search refresh, and a refreshed standalone tray menu.

### KinDeck v0.1.11 Beta
- **Standalone branding & grouped dark-glass tray menu:** Matches KinBar's tray style with quick visibility toggle, layout snapshot Undo, orphaned managed-file recovery, and startup toggle.
- **Folio fence & portal polish:** Seamless Folio headers with soft accent halos, high-contrast active tab pills with item counts, folder portal breadcrumb bar, bottom status footer with inline action button, minimal edge-docked pill tabs, missing-portal Retry recovery, and Auto-sort target selector fixes.
- **Shared KinStudio glass themes:** Recognises the new signature glass finishes and Folio themes with per-fence Appearance overrides preserved.

### KinPulse v0.1.1 Beta
- **Folio HUD overlay:** 22px rounded Compact Pill and Corner Stack layouts with monospace tabular readouts, per-metric tray toggles (`CPU`, `GPU`, `RAM`, `Temperatures`, `Clock`, `Session`), inline thermal/time-check alert strip, fullscreen game detection, configurable hotkeys, and shared KinStudio themes.
- **Optional CPU temperature sensor:** Bundles the official, signed, SHA-256-verified **PawnIO** setup (`v2.2.0`) and prompts once via UAC only when needed.

## Highlights

### KinBar — Your desktop. Your flow.
- **Flexible layouts:** Pick **Fusion**, **Balanced**, **Floating**, or **Unified** during [first-launch setup](mockups/Choose.png). Hover over any island to drag, reorder, or float it anywhere on any monitor.
- **Dynamic Center:** Built-in media controls with timeline scrubbing, opt-in combined notifications inbox with Do Not Disturb, focus timer, configurable utility slot, and in-memory clipboard history with search, filters, and Quick Stash.
- **Customisable App Drawer:** Instant Start Menu search, pinned app grid, custom folders, and quick system shortcuts (**Settings**, **Task Manager**, **Lock**, **Sleep**).
- **Live hover cards:** Hover any widget for instant previews — System (CPU, RAM, GPU, disk, storage), Network speeds and session totals, Clock (date, week number, uptime, calendar), active app window previews, optional Bluetooth Devices, and an optional AI Monitor.
- **Safe taskbar replacement:** Installed copies replace the Windows taskbar automatically, and you can switch back to Windows anytime from **Settings** or by pressing **`Ctrl+Alt+Shift+K`**.

### KinDeck — Clean desktop organisation
- Middle-click and drag on the empty desktop to create a **Fence** or **Folder Portal**.
- Double-click the desktop to quickly hide or show your fences.
- Roll fences up into sleek title bars and use auto-sort rules to keep new files tidy.

### KinPulse — Minimal gaming HUD
- Click-through overlay with live CPU, GPU, RAM, and temperature readouts.
- Automatic fullscreen game detection, global visibility/lock hotkeys, and low-overhead power profiles.

### KinStudio — One look across every app
- Switch between glass themes (**Premium Glass**, **Frosted Obsidian**, **Studio**, **Adaptive Glass**, **Black Pearl**, **Champagne**, **Glacier**, **Graphite**, **Porcelain**, **Midnight**, **Folio Porcelain**, **Folio Smoked Glass**, and more), pick custom accent colours, and tweak opacity and effects across KinBar, KinDeck, and KinPulse together.

## Beta Notice, Privacy & Disclaimer

- **Early beta:** KinBridge, KinBar, KinDeck, and KinPulse are still in early development and are not yet perfect. If you run into any bugs or rough edges, please let us know on GitHub Issues (report security concerns privately using [SECURITY.md](SECURITY.md)).
- **Unsigned installer notice:** These beta installers do not yet carry a paid Windows publisher certificate, so Windows SmartScreen may show an *"Unknown publisher"* warning (*More info → Run anyway*) when you first run them. Every release is tested before publication, contains no malware or adware, and includes verification files so KinBridge can check updates safely.
- **Third-party components:** See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for details on PawnIO, LibreHardwareMonitorLib, and Microsoft Edge WebView2.
- **Privacy:** We do not collect, track, or sell any personal or private data. Your settings and themes stay on your PC, and KinBar's clipboard history stays in memory only.
- **Disclaimer:** Provided **"as is"**, without warranty of any kind, under the [CoreKin Technologies Source-Available License](LICENSE).

## More Links

- [Windows Downloads](downloads/)
- [Roadmap](ROADMAP.md)
- [Developer & Build Guide](docs/DEVELOPMENT.md)
- [Release Guide](docs/RELEASING.md)
- [Security Policy](SECURITY.md)
- [Third-Party Notices](THIRD-PARTY-NOTICES.md)
- [License](LICENSE)
