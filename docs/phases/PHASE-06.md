# Phase 06 — Device lifecycle and recovery

## Scope and acceptance

Keep a single capture session and broadcast ring during output changes. Attach and retire output pipelines independently, preserve native playback protection, and recover selected Windows endpoints using notifications and bounded retries. Handle system suspend and resume on the desktop host. Retain the existing CLI contract and portable Core boundary. Phase 04 physical measurements and Phase 07 remain separate.

Acceptance includes deterministic dynamic routing, notification, timing, shutdown and recovery coverage, warning-free Debug and Release builds, the existing Windows non-audible regression suite, and separately recorded physical checks. Audible checks require approval and the procedure in [Testing](../TESTING.md).

## Dependencies

Use the existing .NET 10, NAudio, Avalonia and xUnit dependencies. Windows power notifications use the Windows power API behind the Windows backend.

## Implementation

- The desktop control thread owns one capture generation and reconciles desired outputs with the Windows catalog. Connecting or disconnecting an output leaves other render threads running. A temporary loss of all outputs keeps the capture session armed.
- Device removal, stream faults and timeouts retire the affected client. Reopening uses a fresh endpoint, current mix format, current native roles and the applicable calibration profile. A new output uses the shared capture timeline and the existing adaptive controller. Reported clock stability and latency evidence keep their existing meanings.
- Default-output callbacks protect the new native path, and new streams start at zero gain until default roles are verified. The desktop and CLI continue to share the session lease.
- Retry limits are five retries after a failed attempt, with 250 ms, 500 ms, 1 s, 2 s and 4 s delays. A stable 30-second interval, a fresh availability transition or an explicit retry can renew the budget. Sleep stops the capture generation and wake waits one second before re-enumerating. The Auto-reconnect setting controls background recovery.
- Overview and Devices show connected, disconnected, connecting, recovering, failed and protected outputs. Devices also exposes Retry and the associated error. Selected endpoint IDs, volume, trims, the active calibration profile and the reconnect preference are persisted locally.

## Verification

Commands run from the repository root for final verification:

```powershell
dotnet build Sonicast.slnx -c Debug --no-restore -warnaserror -m:1 -nr:false
dotnet build Sonicast.slnx -c Release --no-restore -warnaserror -m:1 -nr:false
dotnet test --solution Sonicast.slnx -c Release --no-build --no-restore --filter-not-trait "Category=Hardware"
dotnet test --project tests/Sonicast.Audio.Windows.Tests/Sonicast.Audio.Windows.Tests.csproj -c Release --no-build --no-restore --filter-trait "Category=Hardware"
```

The hardware-independent Debug suite passed 502 tests with zero failures and skips. This retains the 491 tests in the Phase 05 follow-up baseline. In-memory tests exercise hot-add/remove, failed-device isolation, all outputs absent and returning, rapid replacement, native warnings, retry, source invalidation, suspend/resume, settings persistence and synchronized re-entry. In the 32-cycle replacement test, every replacement client was disposed once. The original capture source started once and its healthy render output kept writing without a restart.

### Physical observations

| Scenario | Observation |
|---|---|
| Bluetooth disconnect and reconnect | The desktop showed two connected managed outputs before the check. The maintainer confirmed that the analog output continued audibly when the Bluetooth earbuds were disconnected and that the earbuds automatically returned to Connected after reconnecting. One manual disconnect/reconnect observation, by ear. |
| AUX, USB and live native-role change | Windows enumerated the connected wired endpoint and Sonicast showed it as the protected default. The later unplug and native-role check was interrupted. Continuity during the role change and USB-specific recovery remain pending. |
| Sleep/wake, all outputs removed, long-duration hardware soak | Covered by simulation where applicable. Physical checks remain pending. |

No physical latency or acoustic synchronization was measured in this phase. The Phase 04 physical A/V, acoustic and Managed Mode checks remain in their original test plan.

### Resource observations

Two short process samples were taken during the assisted check. A 5.01 s interactive sample recorded 3.42 process CPU seconds, a 264.5 MiB working set and 765 handles. A 5.02 s sample after the window showed Ready recorded 0.75 process CPU seconds, a 209.3 MiB working set and 891 handles. These are spot observations during an interactive session with other development workloads. The repeated replacement test verifies disposal counts. A steady-state performance and memory soak remains pending.

## Desktop redesign

The desktop window was reduced to one screen: source, playback devices and a single Start/Stop control with the master level. Pages for synchronization, devices and diagnostics were folded into Settings > Advanced without removing engine functions. The interface uses its own control themes, design tokens and icons for buttons, switches, sliders, dropdowns, segmented controls, tooltips and disclosures, with Dark, Light and System appearance. Device rows follow live Windows notifications, so the manual Refresh button was removed. Each row shows a transport icon, the connection state and, while casting, the device's own peak meter. The device slider is the Windows endpoint volume and mute; the Sonicast level per device stays under Advanced. [Volume model](../ARCHITECTURE.md#desktop-interface-and-volume-model) · [D-050](../DECISIONS.md)

### Verification

Release build with warnings as errors passed with 0 warnings. The hardware-independent Release suite passed 507 tests (503 before the redesign plus 4 endpoint volume tests for external updates without echo, single writes, lifecycle release and the fallback level). The 11 non-audible hardware-trait cases passed. A technical review of the volume and lifecycle changes approved them with changes; both confirmed findings (independent COM release and stale notifications after reattachment) were fixed before these runs.

| Check | Result |
|---|---|
| Dark and Light appearance, Settings sheet, Advanced section, narrow (about 500 px) and wide windows | Inspected in the running application |
| Accessible names and keyboard focus for controls | Checked through UI Automation |
| Sonicast slider to Windows and Windows volume keys to Sonicast on the default analog output | PASS, automated through UI Automation; original level restored |
| Mute from Sonicast | PASS through UI Automation |
| Casting to an analog output while wired headphones are the Windows default | PASS: route showed Casting and the maintainer heard the output |
| Windows Volume Mixer change on the casting output | PASS, maintainer-confirmed: the row updated immediately |
| Wired headphones unplugged and plugged back during casting | PASS, maintainer-confirmed: casting continued on the other output |
| Bluetooth hardware volume buttons, USB and HDMI outputs | PENDING (manual) |
| CPU and memory during an active session with meters | Not measured |

## Open limitations

- Output identity is the exact Windows endpoint ID. Re-pairing a device or replacing its driver can require selecting its new endpoint. A headphone profile switch follows the same rule.
- Existing synchronized outputs approach a new timing target at a bounded correction rate. Large changes can take longer to converge. Acoustic alignment still depends on valid calibration and physical measurement.
- A device that is removed and returns between two catalog snapshots keeps its earlier volume control until its next state change. Its Windows volume row may then stop following external changes.
- A driver call that never returns cannot be safely disposed underneath its render thread. Sonicast keeps the lease while draining a retired generation and releases it when the old stream closes or the process exits.
