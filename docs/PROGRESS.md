# Sonicast Progress

_Last updated: 2026-12-13_

## Current phase

**[Release 0.1.0](https://github.com/MahammadPiriyev/sonicast/releases/tag/v0.1.0) was published on 2026-12-13** as the latest release, not a Beta (D-053). The release workflow passed for tag `v0.1.0`, including the installer checks. The intermittent allocation-test failures in the CI workflow (all three Core jobs) were traced to process-wide measurement; the tests now count allocations per audio thread. Hosted confirmation is PENDING. The paragraphs below describe the Beta-named validation builds that preceded it.

**Phase 08 — Windows Beta packaging and release: implementation complete, nothing published.** Version 0.1.0-beta.1 has a per-user installer, a portable ZIP, SHA-256 checksums, a release workflow, MIT license, user documentation and release notes. The workflow passed on a clean hosted Windows runner, including 53/53 install, upgrade and uninstall checks. The local Release suite passed 512 automated cases and 11 non-audible device cases. The maintainer then installed it on Windows 11 and reported installation, playback, wired reconnect, a 30-minute two-output session and uninstall as working. The work is on `main`; the version tag and the release wait for approval. [Phase 08 report](phases/PHASE-08.md)

Open before the Beta is announced: repository visibility, the README screenshot, the SmartScreen wording check, and an intermittent allocation test on the macOS CI job (since addressed, see above). [Release readiness](phases/PHASE-08.md#release-readiness)

## Phase 07 baseline

**Phase 07 — Windows final testing and optimization.** Closed for implementation. The maintainer accepted the code, automated test and performance work. Feature freeze applied. Fixed: Windows volume tracking after a fast reconnect, a stale device list after Stop, private memory growth of about 1.5 MiB per Start/Stop (present since the redesign), and the status line at the minimum width. Runtime-specific publish is now precompiled, which cut the median time to the first window from 3.58 s to 1.95 s. Debug and Release builds passed with warnings as errors; the Release suite passed 511 automated cases and 11 non-audible device cases. A silent session on a muted endpoint measured 6.8–7.6 % of one core with stable memory. Physical checks with audible playback, Bluetooth, USB and HDMI remain PENDING. [Phase 07 report](phases/PHASE-07.md)

## Phase 06 baseline

**Phase 06 — Device lifecycle and recovery.** Desktop output changes use a persistent capture session with independent output attachment and retirement. Windows notifications drive device discovery and bounded recovery. [Phase 06 report](phases/PHASE-06.md)

The desktop was redesigned as a single screen with custom controls, Dark/Light/System appearance and two-way Windows endpoint volume per device. The Release suite passed 507 automated cases and 11 non-audible device cases. Casting, mixer volume sync and a wired unplug/replug were confirmed manually; Bluetooth hardware volume, USB and HDMI checks remain pending. [Desktop redesign](phases/PHASE-06.md#desktop-redesign)

## Phase 05 baseline

**Phase 05 — Windows desktop implementation and non-audible validation complete.** The Avalonia app runs the existing Core and WASAPI paths for system and application capture. It adds live gain, metering, synchronization controls, calibration profiles, device discovery, diagnostics, local preferences and a tray. Debug and Release passed with warnings as errors. The Release suite passed 489 automated cases and 11 non-audible device cases. [Phase 05 report](phases/PHASE-05.md)

The desktop now starts routing from the Connect button on an available output. Disconnect removes the route, and disconnecting the last output stops playback. The app restarts the shared session when its output set changes. The follow-up Release regression suite passed 491 automated cases. [Connect and disconnect](phases/PHASE-05.md#connect-and-disconnect)

## Phase 04 physical baseline

First wired and Bluetooth checks were performed by ear. Acoustic measurements, A/V and Managed Mode checks are pending. [Phase 04 report](phases/PHASE-04.md)

| Area | Status |
|---|---|
| Implementation | Complete (modes, alignment, calibration, latency breakdown, limiter, app source, review fixes) |
| Automated validation | PASS — 482/482, hardware trait 11/11, 0 warnings |
| Physical audio-to-audio sync | Tests A–C by ear: stable playback, no dropouts; Bluetooth trails wired by about 150–200 ms (estimated), aligned with a manual delay. Tests D, F–H PENDING (manual) |
| Physical A/V sync | PENDING (manual) — Test E |
| Managed Mode | Driverless workflow (D-045); physical check PENDING (manual) — Test M |
| Unsupported | Delaying native Mirror Mode playback or video, browser A/V correction, in-app microphone calibration, exclusive mode |

## Completed
- **Phase 03** — production Core on main at the phase baseline `7b61df8`; 279 Windows tests and maintainer-confirmed AirPods + AUX playback and system mirroring. Acoustic offset was audible but not measured.
- **Phase 02B** — portable Core and separate WASAPI backend; historical 250-test Windows baseline with maintainer-confirmed Bluetooth/AUX playback, system capture and duplicate-free mirroring. [Report](phases/PHASE-02B.md)
- **Phase 00** — initialization (`07ad667`).
- **Phase 01** — research and feasibility, CONDITIONAL GO (`24bbec1`).
- **Phase 02** — Windows console prototype `sonicast list | inspect | start | diagnose` (`1f349f8`, initial push):
  - endpoint discovery; tone, process-loopback (EXCLUDE own process tree) and endpoint-loopback sources;
  - bounded broadcast ring with independent readers; one WASAPI shared-mode pipeline per endpoint;
  - feedback rules R1/R3/R4/R5/R7/R8; diagnostics (software timing, estimated drift/latency);
  - 238 automated tests, including simulated N = 1…64 and 7 non-audible device tests;
  - maintainer-confirmed simultaneous Bluetooth and AUX playback, system-audio capture, and duplicate-free mirroring in the tested setup. The outputs still had an audible latency difference. [Phase 02 report](phases/PHASE-02.md)

## Pending verification

- Acoustic synchronization and simultaneous playback to multiple Bluetooth devices remain pending. [Hardware matrix](TESTING.md#hardware-test-matrix)
- Hosted CI check status is available from the [workflow runs](https://github.com/MahammadPiriyev/sonicast/actions/workflows/ci.yml).

## Known blockers / risks
| ID | Status | Next action |
|---|---|---|
| X-1 | Open — process-loopback scope on non-default endpoints | HW-CAP-01 |
| X-2 | Open — second concurrent A2DP sink on Intel SST | HW-BT-02 / HW-BT-12 (needs a 2nd headphone) |
| X-3 | Closed — SDK 10.0.405 builds the original `net10.0-windows` baseline | — |
| X-4 | Open — loopback vs endpoint volume | HW-CAP-03 (optional) |
| X-5 | Deferred to Phase 04 — RATEADJUST | Phase 04 experiment |
| — | Audible Bluetooth/AUX offset, acoustic difference unmeasured | Phase 04 |

## Verification results (Phase 02)
| Check | Result |
|---|---|
| Debug + Release build with `-warnaserror` | PASS (0 warnings) |
| Automated tests (non-hardware) | PASS 231/231 |
| Hardware-trait tests (non-audible) | PASS 7/7 |
| Simulated scalability N = 1…64 | PASS (simulated only) |
| Independent review | APPROVE WITH CHANGES → applied |
| Physical observations | Maintainer-confirmed Bluetooth/AUX playback, system-audio capture and duplicate-free mirroring in the tested setup |

## Next phase

Publish 0.1.0 and keep the open items above visible as known limitations. Phase 09 (Linux audio backend) requires separate approval. [Roadmap](ROADMAP.md)
