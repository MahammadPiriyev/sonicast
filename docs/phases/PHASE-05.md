# Phase 05 — Desktop UI

## Scope and acceptance

Build the Windows Avalonia desktop application on the existing Core and WASAPI backend. The common flow is selecting a source and outputs, starting a session, adjusting volume and stopping it. Expose synchronization modes, manual delay, shared calibration profiles, device availability and the engine's diagnostic evidence. Persist preferences locally and support a resizable window, a notification area icon and graceful shutdown.

Acceptance covers the five accessible desktop views in both themes, real engine integration, shared CLI/Desktop session ownership, deterministic tests and non-audible verification. Phase 04 acoustic measurement, physical A/V and Managed Mode checks remain separate. This phase adds no installer or audio backend.

## Dependencies

Use .NET 10, Avalonia Desktop and Fluent 12.2.1, CommunityToolkit.Mvvm 8.4.2, the existing WASAPI backend and xUnit. See the [decision log](../DECISIONS.md).

## Implementation

- Overview selects Windows system audio or a running application, selects multiple available mirror outputs and starts or stops the engine. Per-output and master sliders apply live gains. The signal display shows recent real capture peaks in dBFS.
- Synchronization exposes Low Latency, Synchronized and Video modes, optional automatic alignment, and per-output trim. The editor reads and writes the CLI calibration profile format. Stored profile delay applies when an explicit trim is absent. Offset evidence comes from the engine. Settings apply on the next Start except volume, theme and desktop behavior.
- Devices reports Windows endpoint availability, inferred transport and protected default outputs. Diagnostics reports per-output state, clock drift, queues, counters and latency stage evidence, as well as estimated CPU usage and process memory.
- Settings support System, Dark and Light appearances, target buffering, calibration navigation, local preferences and version information. The notification area supports showing the window, stopping a session and quitting. Duplicate launches activate the current window. The shared CLI/Desktop lease covers starting, streaming and cleanup.

## Verification

Run from the repository root on Windows:

```powershell
dotnet restore Sonicast.slnx
dotnet build Sonicast.slnx -c Debug --no-restore -warnaserror -m:1 -nr:false
dotnet build Sonicast.slnx -c Release --no-restore -warnaserror -m:1 -nr:false
dotnet test --solution Sonicast.slnx -c Release --no-build --no-restore --filter-not-trait "Category=Hardware"
dotnet test --project tests/Sonicast.Audio.Windows.Tests/Sonicast.Audio.Windows.Tests.csproj -c Release --no-build --no-restore --filter-trait "Category=Hardware"
```

| Check | Result |
|---|---|
| Debug and Release builds | Passed, 0 warnings and 0 errors |
| Deterministic tests | 489 passed, 0 failed, 0 skipped. Includes all 482 baseline tests and 7 desktop tests. |
| Non-audible WASAPI tests | 11 passed, 0 failed, 0 skipped |
| Desktop visual review | Windows Release window, Dark and Light screenshots, keyboard page navigation, real endpoint enumeration, theme restored after restart, close-to-tray and relaunch restoring the same window |

Synthetic integration exercised the Core engine with a tone producer and in-memory sinks for live gain, capture metering, runtime native-output muting and deterministic cleanup. The visual review used the real application and Windows endpoint catalog with no playback started.

## Launch

```powershell
dotnet run --project .\src\Sonicast.Desktop\Sonicast.Desktop.csproj -c Release
```

## Connect and disconnect

Choose a source in Overview and press **Connect** beside an available output in Overview or Devices. The app starts the session immediately. The device reads **Connected** when its engine pipeline is running. During startup the row reads **Connecting…**. Windows default outputs continue playing directly and remain protected.

Connecting another output or disconnecting one of several outputs rebuilds the session using the current source and the updated output set. This can briefly interrupt playback on the remaining outputs. If a replacement session fails to start, the app attempts to restore the previous outputs. Disconnecting the last output stops the session. Windows handles Bluetooth pairing and hardware connections.

The Debug and Release build commands above passed with zero warnings and errors. The Release deterministic command passed 491 cases, with zero failures or skips, including simulated route changes and restoration after a failed connection. The running desktop displayed Connected for a Windows output. The hardware-trait suite was last run for the initial Phase 05 verification.

## Open limitations

- Windows process loopback requires build 20348 or later. The desktop source picker shows applications with visible top-level windows. The CLI can address a background process by PID. Original Windows playback remains outside the desktop engine.
- Calibration is manual and never uses a microphone. `SoftwareLocked` describes software clock and queue stability. Video mode reports an advisory offset for a compatible player. Physical Bluetooth/AUX alignment, A/V and Managed Mode confirmation remain in the Phase 04 hardware plan.
- Endpoint discovery uses Refresh and session startup. An output that disconnects during playback may require a session restart after reconnecting. Audible desktop playback was left for explicit approval under the existing hardware procedure.
- Idle windows suspend audio snapshot polling. Formal idle CPU profiling and a full screen-reader audit were outside the visual review.
