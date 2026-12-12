# Sonicast Progress

_Last updated: 2026-12-12_

## Current phase
**Phase 04 — Opt-in synchronization implemented; physical acoustic validation pending.** See the [Phase 04 report](phases/PHASE-04.md).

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

Verify Phase 04 on Windows, including the physical calibration/error and sustained drift measurements. Phase 05 requires separate approval. [Roadmap](ROADMAP.md)
