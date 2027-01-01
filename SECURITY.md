# Security Policy

## Supported Versions

Security fixes are targeted at the latest release on Windows 10 (build 19041+) and Windows 11 x64:

| Product | Supported Version |
| --- | --- |
| KinBridge | `1.0.x Beta` |
| KinBar | `0.5.x` |
| KinDeck | `0.1.x` |
| KinPulse | `0.1.x` |

## Reporting a Vulnerability

**Please do not open a public GitHub issue for security vulnerabilities.**

Instead, report suspected vulnerabilities privately using **GitHub Private Vulnerability Reporting** on `CoreKin-Technologies/KinBridge` (*Security → Advisories → Report a vulnerability*).

When reporting, please include:
- Affected app and exact version (`KinBridge`, `KinBar`, `KinDeck`, or `KinPulse`).
- Windows version/build (e.g., Windows 10 22H2 build 19045, Windows 11 24H2).
- Clear reproduction steps or a minimal proof of concept.
- Potential impact (e.g., privilege escalation, update verification bypass, IPC spoofing, data exposure).

## Security Architecture & Guarantees

KinBridge is built to remain AV-friendly and strictly scoped to the signed-in Windows user:

- **No injection or global input hooks:** Zero DLL injection, `explorer.exe` patching, `Winlogon\Shell` edits, or `WH_KEYBOARD_LL` / `WH_MOUSE_LL` global hooks. KinBar and KinDeck use zero kernel drivers; KinPulse's optional CPU temperature bridge uses the signed, SHA-256-pinned PawnIO driver via an Admin-protected `%ProgramFiles%\CoreKin\KinPulseSensor\` helper installed once with UAC.
- **Scoped local IPC:** `KinBridgeNode` named pipes run with `PipeOptions.CurrentUserOnly` on both server and client streams to prevent cross-user pipe squatting.
- **Update verification:** Online updates query `CoreKin-Technologies/KinBridge` on GitHub, enforce canonical download hosts and exact byte length, and verify the published SHA-256 digest. Authenticode-signed `KinBridge` builds require a valid Windows Authenticode signature matching the running leaf certificate (rejecting self-signed and local test certificates; rotating the certificate requires a manual upgrade). Unsigned beta builds verify a detached ECDSA P-256 release signature (`.sig`) bound to `(product, version, sha256)` against the embedded public key in `src/KinBridge.App/ReleaseKey.cs`.
- **Staged install locking:** During install/update execution, `KinBridge` holds a read-share handle across final verification and process launch to prevent TOCTOU tampering.
- **WebView2 sandboxing:** The manager UI loads solely from a mapped virtual host (`https://kinbridge.local`) with a strict CSP, disabled devtools/context menus/host objects, blocked external navigation, and HTML escaping on dynamic fields.
- **Clipboard privacy:** KinBar's clipboard history stays strictly in memory (max 15 items, never written to disk) and honors Windows clipboard privacy flags used by password managers.
- **No embedded secrets:** Source releases contain no API keys, tokens, or signing keys.
