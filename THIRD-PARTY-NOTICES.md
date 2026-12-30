# Third-Party Notices

This repository and its official releases include or depend on the following third-party software components, each governed by its own licence.

## PawnIO

- **Component:** `PawnIO_setup.exe` (v2.2.0), bundled unmodified in KinPulse (`redist/PawnIO_setup.exe`) and installed silently on first setup when not already present on the system.
- **Author:** namazso
- **Licence:** GNU General Public License v2.0 or later (GPL-2.0-or-later) with linking exception.
- **Source & Releases:**
  - <https://github.com/namazso/PawnIO>
  - <https://github.com/namazso/PawnIO.Setup>
- **Verification:** SHA-256 `1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032` and valid Authenticode signature verified at build time; SHA-256 re-verified before elevated execution.
- **Notes:** PawnIO is redistributed unmodified from its official release and is not covered by the CoreKin Technologies Source-Available License.

## LibreHardwareMonitorLib

- **Component:** `LibreHardwareMonitorLib` NuGet package (used by KinPulse for CPU temperature reporting).
- **Licence:** Mozilla Public License 2.0 (MPL-2.0).
- **Source:** <https://github.com/LibreHardwareMonitor/LibreHardwareMonitor>

## Microsoft Edge WebView2 SDK

- **Component:** `Microsoft.Web.WebView2` NuGet package (used by KinBridge Manager UI).
- **Licence:** Microsoft WebView2 SDK Licence Terms.
- **Documentation:** <https://developer.microsoft.com/en-us/microsoft-edge/webview2/>
