# Phase 07 — Windows final testing and optimization

**Status:** closed for implementation. The maintainer accepted the code, automated test and performance results. Physical checks listed below stay PENDING until they are executed.

## Objectives and scope

Bring the Windows desktop build to a stable, measured state for a public Beta. Feature freeze applies: fix defects, reduce measured overhead and polish the existing single screen without new pages or functions. Packaging, an installer and publishing a release belong to Phase 08 and need separate approval.

## Acceptance criteria

- Known defects fixed with regression tests; no regression in the existing suite.
- Debug and Release builds pass with warnings as errors.
- CPU, memory, startup, handles and threads measured before and after any optimization, with simulated and physical results kept apart.
- Physical checks either executed and recorded, or listed as PENDING with the reason.
- Release blockers separated from issues that can follow the Beta.

## Dependencies

Phase 06 baseline `eeddfc1`. No new packages. Physical checks need the maintainer's devices and explicit approval for audible playback.

## Fixes

| Defect | Cause | Fix | Regression test |
|---|---|---|---|
| Windows volume tracking stopped after a fast disconnect and reconnect | A device that left and returned between two inventory snapshots looked unchanged, so its row kept a volume interface that no longer raised notifications | Every inventory renews the volume control of each present row. The swap keeps the slider visible, and each notification is bound to the control that raised it | `ADeviceThatReturnsBetweenSnapshotsKeepsFollowingWindows`, `RenewingAVolumeControlDoesNotHideTheSlider` |
| Device list could stay out of date after Stop | Idle device notifications are ignored during a session | The catalog is read once when a session ends | `DevicesAddedDuringASessionAppearAfterItStops` |
| Private memory grew about 1.5 MiB per Start/Stop | Each start and stop replaced the device lists, so every row view was rebuilt and the replaced views were retained | Unchanged lists are kept | `StartAndStopKeepTheDeviceListsWhenTheirRowsAreUnchanged` |
| Status line cut off at the minimum window width | The master slider kept its full width | Narrow layout shortens the master slider and lets the status wrap to two lines | Inspected in the running app |

The memory growth was present at `eeddfc1`. It was isolated by elimination: 200 view-model sessions with a fake backend, 120 engine sessions with fake devices, 60 process-loopback capture cycles and 60 render start/stop cycles of silence on an endpoint muted in Windows all showed no growth. The growth appeared only with the Avalonia views. With a 128 MiB managed heap cap, the unfixed app terminated during the third batch of 40 cycles.

A technical review approved the volume and refresh changes. Its one note, a late notification from a replaced control passing the stale-notification guard, was fixed by binding each handler to its control.

## Performance

Host: Windows 11, 16 logical CPUs, .NET 10, Release build, framework-dependent. Process counters come from the OS (`TotalProcessorTime`, working set, private bytes, handle and thread counts). The UI Automation client that drove the app was a separate process. Other desktop workloads were running, so short samples carry noise.

### Startup (time to first window)

| Build | Runs | Median | Range |
|---|---:|---:|---:|
| JIT (`dotnet build`) | 5 | 3.58 s | 2.56–10.05 s |
| ReadyToRun (`dotnet publish -r win-x64 -p:PublishReadyToRun=true`) | 5 | 1.95 s | 1.45–3.39 s |

RID-specific publish now precompiles by default (`PublishReadyToRun` when a runtime identifier is set). The first cold launch after a build is the slowest in both cases.

### Idle and active

| State | CPU | Private | Working set | Handles | Threads |
|---|---:|---:|---:|---:|---:|
| Idle, 30 s after start, 60 s sample (2 runs) | 0.02–0.05 CPU-s per 60 s (≈0 %) | 118–130 MiB | 189–201 MiB | 718–719 | 29–31 |
| Active, one output, window visible, meters on (2 samples, 60 s and 180 s) | 6.8–7.6 % of one core (0.43–0.48 % of all CPUs) | 132–156 MiB | 210–238 MiB | 847–878 | 35–38 |

The active session cast system audio to the Speakers endpoint, which Windows reported as muted at volume 0 before and after each run. Nothing was audible and no Windows setting was changed. Over 180 s of an active session private memory stayed within 153.9–155.8 MiB.

### Repeated Start/Stop (40 cycles per batch, 400 ms on and off)

| Build | After batch 1 | After batch 2 | After batch 3 |
|---|---:|---:|---:|
| `eeddfc1` | 193.7 MiB | 251.2 MiB | — |
| Phase 07 before the list fix | 215.9 MiB | 289.9 MiB | terminated under a 128 MiB heap cap |
| Phase 07 | 156.7 MiB | 161.1 MiB | 161.5 MiB |

Private bytes after each batch, from a fresh start at about 130 MiB. Handles stayed within 805–843 in every run and the session returned to Ready each time.

### Simulated outputs (no device)

`tools/Sonicast.Core.Benchmarks`, paced mode, synchronization on, tiered compilation off, synthetic tone, fake sinks with injected clocks between −500 and +484 ppm. These figures describe the Core on this host, not Bluetooth or acoustic behaviour.

| Outputs | Window | Process CPU (one core) | Underruns / overruns / drops | Stop |
|---:|---:|---:|---|---:|
| 2 | 15 s | 3.4 % | 0 / 0 / 0 | 27 ms |
| 3 | 15 s | 1.1 % | 0 / 0 / 0 | 40 ms |
| 5 | 15 s | 3.5 % | 0 / 0 / 0 | 38 ms |

In the 15 s two-output run both correction values were still at the 5000 ppm limit while the queues converged. Two repeated 30 s runs ended at 186–196 ppm and 382–702 ppm with the same zero counters. Convergence after a large offset is a known limitation, not a regression.

No architectural change was made. Idle polling was already event-driven: the 50 ms UI timer runs only during a session, device notifications are debounced, and settings writes are coalesced.

## Interface polish

The existing design was kept. Checks in the running Release build: Dark appearance at 900 × 1000 and at the 480 px minimum width under 125 % scaling, focus rings on every interactive control theme, loading, empty and error states, text wrapping of alerts and captions. The narrow footer fix above is the only visual change. Light appearance was reviewed in Phase 06 and not re-inspected here because switching it changes the maintainer's saved preference.

## Verification

```powershell
dotnet build Sonicast.slnx -c Debug --no-restore -warnaserror -m:1 -nr:false
dotnet build Sonicast.slnx -c Release --no-restore -warnaserror -m:1 -nr:false
dotnet test --solution Sonicast.slnx -c Release --no-build --no-restore --filter-not-trait "Category=Hardware"
dotnet test --project tests/Sonicast.Audio.Windows.Tests/Sonicast.Audio.Windows.Tests.csproj -c Release --no-build --no-restore --filter-trait "Category=Hardware"
```

| Check | Result |
|---|---|
| Debug and Release builds, warnings as errors | PASS, 0 warnings |
| Hardware-independent Release suite | PASS 511/511 (507 baseline + 4 new) |
| Non-audible hardware-trait suite | PASS 11/11 |
| Silent active session and 120 Start/Stop cycles on a muted endpoint | PASS, see Performance |

### Physical validation

The maintainer approved silent measurement only. Available device for later checks: wired AUX headphones.

| Scenario | Status |
|---|---|
| Silent casting, Start/Stop and memory soak on the muted Speakers endpoint | Executed (see Performance) |
| Fast unplug and replug of wired headphones, then Windows volume keys | PENDING (manual): validates the reconnect fix on hardware |
| Bluetooth disconnect/reconnect, Bluetooth hardware volume keys | PENDING (manual): no Bluetooth device available |
| USB and HDMI outputs | PENDING (manual): no device available |
| Bluetooth and AUX synchronization, A/V, Managed Mode, pause/resume/seek, long playback (Phase 04 tests A–H, M) | PENDING (manual) |
| Sleep/wake, default endpoint change during playback, all outputs removed | Covered by simulation in Phase 06; physical PENDING |

## Release readiness

### Blockers for a public Beta

None from automated or silent checks. Two items should be run before the Beta is announced, because they cover the main promise of the product and need only the available headphones:

1. Fast unplug and replug of the wired headphones while idle and while casting, then Windows volume keys (manual, non-audible part first).
2. One audible two-output session with AUX and the second analog output, 30 minutes, listening for dropouts and duplication.

### Can follow the Beta

- Bluetooth, USB and HDMI physical matrices and the Phase 04 acoustic and A/V measurements.
- The remaining row views still rebuild when the device set really changes. Memory is released in that case in the measured runs, but the retention path inside the view layer was not traced.
- Diagnostics rows in the closed Settings sheet are rebuilt about once per snapshot during a session. Memory is stable; the cost is included in the active CPU figure above.
- Startup measurements are from a framework-dependent build. Self-contained packaging is Phase 08.

## Known limitations

Phase 06 limitations remain except the rapid reconnect volume issue, which is fixed. Bluetooth latency is set by the device and the Windows audio stack; Sonicast can delay faster outputs to match it but cannot remove it. Acoustic alignment and A/V offset have not been measured on hardware.

## Documentation updates

`PROGRESS.md`, `ROADMAP.md` (Windows-first release order), `TESTING.md` (resource measurement procedure), `DECISIONS.md` (D-051), Phase 06 limitations.
