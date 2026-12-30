# KinBar Roadmap — CoreKin Technologies

This roadmap tracks the evolution of **KinBar**, our AV-friendly, modular frosted-glass taskbar for Windows, designed to share visual tokens and UX patterns with future **KinDeck** desktop fences.

## KinBridge Suite Roadmap (Planned)

Cross-app features spanning **KinBridge**, **KinBar**, and **KinDeck** over `KinBridgeNode` named-pipe IPC:

- **Synchronized Workspaces / Modes** — Define named modes (e.g., *Work*, *Focus*, *Gaming*, *Coding*) inside KinBridge and broadcast `workspace.activate` to switch KinBar layout/quiet mode and KinDeck fence visibility or side-tab roll-up together.
- **Unified Command Palette** — Upgrade KinBar's quick launcher to search Start Menu apps, clipboard/notes, **and** KinDeck fences, tabs, and portal items alongside instant suite actions.
- **Drag-to-Fence / Cross-App Routing & 1-Click Suite Backup** — Route files, URLs, or clipboard items from KinBar directly into KinDeck fences/tabs, plus export/import atomic suite config backups (`.kinbundle`) across all three apps.

## v0.5.0 — KinBar Fusion

- Unified and Floating layouts with adjustable gaps, automatic centring and wrapping.
- Drag to reorder or detach islands. Save their positions and lock the layout.
- Magnetic joining of neighbouring groups remains a future enhancement.

## v0.4.0 — KinBar Glass

- Premium Glass dock and floating capsules with position-based wallpaper tint, moving pointer light, rounded ends and a solid fallback.
- Five accent choices, opacity control, optional Windows appearance matching, compact resource rings and Spin / Pulse / Off launch feedback.
- Follow-up work includes per-display wallpaper matching and further colour presets.

## v0.3.0 — KinBar Alpha

- Preview at startup, session-only Replacement, independent Guardian, emergency restore and automatic recovery from a single process failure.
- Explorer notification recovery, selected dock display, disconnected screen fallback and a clock independent of telemetry.
- Release checks include live launch and switching, forced exits, normal restoration and a simulated Explorer restart. Remaining hardware validation covers physical monitor changes, mixed DPI, sleep/resume and an actual Explorer restart.

## Setup and startup

- **Start with Windows** is available after installation and in Control Center → System. It uses the current user's Run key and stays unavailable during temporary tests.

## Next milestones

- **Prism** — Clock, media and performance islands expand in place, with one expanded surface at a time.
- **Flow** — Optional contextual activity, audio controls and notifications in the hub.
- **Guardian** — Expand Alpha recovery with permission visibility, release signing and compatibility checks.

## v0.2.0 — Command Center
- Independent bar and hover settings for disk activity and storage capacity.
- Automatic Explorer pin detection on startup and while running, packaged apps, grouped window previews, local drag reordering and app menus.
- Phase 2 includes independent bar and hover visibility, GPU engine load, VRAM, disk rates and rolling performance graphs.
- Phase 3.1 and 3.2 introduce the tabbed Command Center and local Codex usage monitoring.
- Further provider integrations, audio controls and visual polish remain planned.
- Further Corin integration is deferred to a later release.

## Prototype baseline
- **Seamless Unified Linked Bar** — zero gaps between linked widgets inside a single Windows 11 Acrylic bar with crisp 1px hairline dividers and DWM-matched 8px corners (no corner halo).
- **Magnetic Link & Unlink** — hover-only drag grips; drag horizontally to reorder, pull off onto desktop or second monitor as independent floating mini-widgets, snap back magnetically with Snap-Glow preview.
- **Real Windows Taskbar Sync** — automatically imports pinned classic & Store/UWP `.lnk` shortcuts from the user's Windows taskbar and merges with live event-driven running apps.
- **Customisable App Drawer** — Start Menu instant search, customisable pinned app grid, right-click pin to Drawer/Bar, and quick system actions (Settings, Task Manager, Lock, Sleep).
- **Universal Anti-Flicker Hover Popovers** — 180ms hover-in / 260ms hover-out grace across every widget:
  - **Main Center Command Deck**: expanded SMTC Media Player and in-memory password-manager-safe Clipboard History (text + copied screenshots).
  - **Hardware Diagnostics Card**: CPU specs/cores/utilization/thermal readout, RAM breakdown, GPU specs, VRAM and busiest engine load, Fixed Drives/SSDs capacity bars, Network adapter/IP/speed.
  - **Clock Detail Card**: full date, ISO week number, timezone, system uptime.
  - **App Preview Card**: full title, status badge, Focus/Minimise/New Window/Pin/Close.
- **Toggleable Widgets** — enable/disable individual widgets right from Settings (disabled widgets pause their background work).
- **Switchable Theme Token System** — *Frosted Obsidian*, *Studio / Mission Control*, and *Adaptive Glass* (cached wallpaper accent sampling).
- **Safe Preview Mode (ON by default)**, **Fullscreen/Game Auto-Hide**, and **Opt-in Corin Bridge (OFF by default)**.

## v1.x — Polish & Personal Power Widgets (Planned)
- Smooth spring animations when detaching/re-merging widgets and rearranging inside the unified bar.
- Per-widget quick resize & custom accent override.
- Optional **Weather**, **Calendar Agenda**, **Volume Mixer**, and **Focus Timer** modular widgets.
- **Subtle live weather animations** — Gentle drifting clouds, rain/snow particles, sun glow, and starry night shimmer inside the Weather pill and forecast card (respecting Windows reduced motion).
- Custom App Drawer folders/categories and drag-to-reorder pinned drawer tiles.
- Native multi-monitor taskbar option (mirror bar or assign widgets per display).
- **Self-contained portable mode** — Keep the profile, layouts, themes, notes and other user data beside the executable so a writable USB drive can carry them between compatible PCs. Keep Windows startup registration local to each PC and opt-in.

## v2.0 — Business & IT Management Mode (Deferred / Planned)
> Intentionally kept clean and out of v1's UI while preserving `IWidgetPack` / `ICapsuleDescriptor` interfaces underneath.
- Re-introduce **Personal vs. Business Workspace Profiles** backed by pluggable widget packs.
- **CoreKin IT Ops Pack**: workstation health, endpoint status, LAN/VPN connectivity checks, uptime SLA badge, quick remote-support tools.
- **Business Workflow Capsules**: ticket queue summary, calendar meeting countdown, quick client/asset search.
- Signed third-party/CoreKin plugin pack loader (strictly sandboxed & opt-in).

## Ecosystem — Corin & KinDeck (Future)
- **Corin Companion** — bidirectional local named-pipe bridge (`\\.\pipe\CoreKin.KinBar.Corin.v1`) with Constellation edge-pulse alerts, quick commands, and live status summaries (always opt-in).
- **KinDeck Desktop Fences** — reuse `CoreKin.UI.Tokens` for cohesive frosted-glass desktop organisation sharing themes, Adaptive Glass, and Magnetic Link physics with KinBar.
