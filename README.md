# TabletMonitor-LockFix

**English** | [简体中文](README.zh-CN.md)

![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg) ![Language: C%23](https://img.shields.io/badge/Language-C%23-512BD4.svg) ![Platform: Windows x64](https://img.shields.io/badge/Platform-Windows%20x64-0078D4.svg)

An unofficial C#/.NET extension for [TabletMonitor](https://github.com/hpixsel/TabletMonitor), designed to prevent or recover from USB extended-display interruptions when Windows is locked or its display powers off automatically. The patch is loaded into the original Windows application through a .NET Startup Hook without replacing the original executable.

## 1. Background and scope

When a tablet is connected over USB as an extended display using TabletMonitor 0.2.3, locking Windows with `Win + L` or allowing the computer's display to turn off automatically may interrupt the connection. After unlocking, the user may have to select **Connect** again manually.

LockFix aims to preserve the existing USB session during temporary desktop capture failures. If the session is lost, it attempts to reconnect to the same previously connected USB device after the ordinary desktop becomes available. It also provides an optional black cover for the virtual display and a system keep-awake request while an eligible USB session is active.

This is not a replacement for TabletMonitor, a Wi-Fi connectivity fix, or a way to access the Windows secure desktop.

## 2. Requirements and compatibility

| Item | Requirement / scope |
| --- | --- |
| Host application | TabletMonitor 0.2.3, Windows x64 (`TabletMonitor-0.2.3-win-x64.exe`) |
| Host assembly | `TabletMonitor`, assembly version `0.2.3.0` |
| Author's environment | Windows 11 Home, x64 |
| Connection | A previously authorized USB tablet using the host's normal setup |
| Patch target | C#, `net10.0-windows`, WPF, x64 |
| Source build | .NET 10 SDK with Windows Desktop targeting support |

The patch depends on private members of the specified host build. Other releases, modified builds, architectures and Windows editions are not established as compatible. The author's environment is not a comprehensive test matrix. A successful source build does not establish runtime compatibility.

## 3. Download and install

1. Download the matching Windows executable from [TabletMonitor Releases](https://github.com/hpixsel/TabletMonitor/releases). Complete the original tablet setup and USB authorization first. The author's setup uses the Windows executable with its bundled tablet APK; follow the original application's instructions.
2. Obtain `Start.bat` and `TabletMonitorLockFix.dll` from this project's Releases section if a binary package is available, or build them from source as described below.
3. Fully exit TabletMonitor, including any tray instance. Create a writable installation directory and place both patch files beside the original executable.

```text
TabletMonitor/
├── TabletMonitor-0.2.3-win-x64.exe
├── Start.bat
└── TabletMonitorLockFix.dll
```

`Start.bat` also accepts the fallback filename `TabletMonitor.exe`, but renaming a different release does not make it compatible. A location such as `%LOCALAPPDATA%\Programs\TabletMonitor` avoids unnecessary administrator permissions; an existing installation directory is also acceptable if writable. Do not mix files from different packages.

4. Double-click `Start.bat`. It checks for an existing TabletMonitor process in the current session, sets `DOTNET_STARTUP_HOOKS` for the launched process and starts the host. Launching the EXE directly does not normally load this patch.
5. Connect the tablet through the original application using USB. Check the log at `%LOCALAPPDATA%\TabletMonitorLockFix\LockFix.log` for `HOOK ENTER`, `HOST CONTRACT OK` and `MONITOR ACTIVE`; after connecting, check `CAPTURE GUARD ACTIVE` or investigate its fallback message.

No machine-wide startup-hook environment variable is required. The SDK is needed to compile the project, not merely to copy its files. Execution still depends on the original host's compatible .NET runtime and Windows Desktop components.

## 4. Everyday usage

- Configure resolution, scaling and frame rate in TabletMonitor rather than changing these independently in Windows while using the extension. This follows the author's observed workflow.
- Verify the connection is USB. Disable **Connect automatically** in the host if automatic Wi-Fi selection interferes with USB usage.
- A static image may produce a reported frame rate of zero; this alone does not establish a connection failure. Test with changing content.
- To check recovery, lock with `Win + L`, unlock and confirm that the tablet displays changing content again. Separately test automatic display power-off. A retained session and a successful automatic reconnection are different outcomes.
- The black cover is best effort: it does not turn off the tablet panel, guarantee delivery of black frames, or provide a privacy/security boundary. Do not rely on it to conceal confidential content.
- While an eligible USB session is active, the patch requests that Windows remain awake without requesting that its display stay on. This may increase power consumption. Explicit sleep, hibernation, lid closure and unplugging USB may still interrupt the connection.

### Start at Windows sign-in (optional)

Create a shortcut to `Start.bat`. Press `Win + R`, enter `shell:startup` and copy the shortcut into the opened folder. This starts the application at the current user's next sign-in, not before sign-in. `shell:common startup` is the all-users alternative and may require additional permissions. The shortcut does not guarantee an automatic USB connection: the host's device availability, authorization and connection settings still apply.

## 5. Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows x64. Verify that an installed SDK begins with `10.0.`:

```powershell
dotnet --list-sdks
dotnet --info
where.exe dotnet
```

From the repository root, run:

```powershell
.\Build.bat
```

The script invokes `Build.ps1`, removes previous `output/` and `artifacts/build/` directories, builds `Hook/LockFix.csproj` in Release configuration, copies the two deployment files and prints the DLL's SHA-256 hash. Back up any needed previous outputs before running it. The expected result is:

```text
output/
├── Start.bat
└── TabletMonitorLockFix.dll
```

No third-party NuGet package references are declared in the project. SDK reference packs and restore facilities may still be required. To inspect or edit the source in VS Code, open `TabletMonitor-LockFix.code-workspace`; the default build task runs the same PowerShell build script.

## 6. Optional configuration

All switches are disabled unless set to the string `1`. Edit a local copy of `Start.bat` and insert the desired `set` command before `start "" "%APP%"`, then restart the host. Leave the other options unset for default behavior.

| Environment variable | Effect when set to `1` |
| --- | --- |
| `TABLETMONITOR_LOCKFIX_LEGACY_RESUME` | Disable FastResume; retain the capture guard and the host's normal retry path. |
| `TABLETMONITOR_LOCKFIX_NO_BLANK` | Disable the virtual-display black cover and its refresh requests. |
| `TABLETMONITOR_LOCKFIX_ALLOW_SLEEP` | Disable the patch's system keep-awake request; normal Windows power policy applies. |

Example:

```bat
set "TABLETMONITOR_LOCKFIX_ALLOW_SLEEP=1"
```

## 7. Architecture overview

The Startup Hook validates the host and initializes a WPF session monitor. The monitor combines Windows session lock, display power and suspend notifications. A capture guard delays only selected capture errors during these interruptions; recovery requires an unblocked state and the ordinary `Default` input desktop. FastResume reuses the original capture worker and host pipeline. If unavailable, the normal host retry path remains available. When the USB session is lost, a bounded recovery procedure uses the host's connection method for the same eligible device.

The patch does not implement an independent capture/encoding pipeline or modify the original executable. Its reflection-based integration is version-specific and still carries runtime compatibility and timing risks.

## 8. Troubleshooting and removal

| Symptom | First check |
| --- | --- |
| Patch does not load | Confirm both files are beside the correct EXE; exit all current-session instances and use `Start.bat`. |
| Host rejected | Check `UNSUPPORTED HOST OR ARGUMENTS` or `HOOK FAILED`; use the specified original host build. |
| Tablet does not recover | Confirm USB, ordinary desktop availability and both logs. Try the capture-guard fallback switch for diagnosis. |
| Black cover flickers or remains | Try `TABLETMONITOR_LOCKFIX_NO_BLANK=1` after restarting. |
| Computer stays awake | This may be the intended keep-awake request; use `TABLETMONITOR_LOCKFIX_ALLOW_SLEEP=1` to opt out. |

Logs:

- Patch: `%LOCALAPPDATA%\TabletMonitorLockFix\LockFix.log`
- Rotated patch log: `%LOCALAPPDATA%\TabletMonitorLockFix\LockFix.previous.log`
- Host log (as documented in the project): `%LOCALAPPDATA%\TabletMonitor\log.txt`

To remove the patch, fully exit the host, remove `Start.bat` and `TabletMonitorLockFix.dll`, remove any startup shortcuts created for the patch, and launch the original executable directly. Optional logs may be deleted after preserving diagnostic evidence. Do not delete the original executable or its application data as part of patch removal.

## 9. Documentation and contributions

Detailed technical documentation is currently available in Simplified Chinese:

- [Architecture and implementation](docs/01-架构与实现原理.md)
- [Development, build and debugging](docs/02-开发编译与调试.md)
- [Testing and troubleshooting](docs/03-测试与故障排查.md)

When opening an issue, include the exact host filename/build, Windows edition and build, USB connection details, reproduction steps, timestamps, relevant configuration switches and sanitized logs from both applications. Remove identifiers and sensitive content before posting. Contributions should preserve the host checks, device matching, ordinary-desktop gating and cleanup behavior. The acceptance checklist in the testing document describes expected outcomes, not completed test results.

## 10. License and acknowledgements

LockFix is distributed under the [MIT License](LICENSE). The original [TabletMonitor project](https://github.com/hpixsel/TabletMonitor) is maintained separately by its own developer(s); this extension is unofficial and is not endorsed by or affiliated with them. Obtain the original host and its dependencies from their respective sources and respect their licenses.

The patch is provided as is. Use it only with devices you are authorized to connect, and stop using it if unexpected display, input, power or connection behavior occurs.
