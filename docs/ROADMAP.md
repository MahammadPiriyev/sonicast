# Sonicast Roadmap

Every phase follows the completion protocol in [Phase completion protocol](#phase-completion-protocol).
**No phase starts without explicit user approval.**

| Phase | Name | Status |
|---|---|---|
| 00 | Initialization | Complete (commit 07ad667) |
| 01 | Research and Feasibility | Complete — CONDITIONAL GO |
| 02 | Windows Proof of Concept | Complete for the tested Bluetooth and AUX configuration ([PHASE-02.md](phases/PHASE-02.md)) |
| 02B | Cross-platform architecture | Complete. Maintainer-confirmed Bluetooth/AUX, system capture, and duplicate-free mirroring. [Report](phases/PHASE-02B.md) |
| 03 | Production Core Audio Engine | Main at the Phase 03 baseline, with Windows and maintainer playback validation ([report](phases/PHASE-03.md)) |
| 04 | Synchronization and latency compensation | Software complete with automated validation; physical audio and A/V validation pending ([report](phases/PHASE-04.md)) |
| 05 | Avalonia desktop UI | Implemented and validated without audible playback ([report](phases/PHASE-05.md)) |
| 06 | Device lifecycle and recovery | Implemented; Bluetooth, USB and HDMI physical checks pending ([report](phases/PHASE-06.md)) |
| 07 | Windows final testing and optimization | Closed for implementation; physical checks PENDING ([report](phases/PHASE-07.md)) |
| 08 | Windows Beta packaging and release | Complete: [0.1.0](https://github.com/MahammadPiriyev/sonicast/releases/tag/v0.1.0) published ([report](phases/PHASE-08.md)) |
| 09 | Linux audio backend | Planned |
| 10 | macOS audio backend | Planned |
| 11 | Cross-platform testing and optimization | Planned |
| 12 | Cross-platform packaging and stable release | Planned |

**Release strategy: Windows first.** The Windows build ships as release 0.1.0 before other platforms (D-053). Linux and macOS backends follow on the same portable Core, and the stable cross-platform release comes after their validation. [D-051](DECISIONS.md)

## Phase 00 — Initialization
- **Objectives:** repository structure, coding standards, documentation.
- **Deliverables:** `docs/*`, `README.md`, `.gitignore`, `.editorconfig`.
- **Acceptance:** repository structure and documentation in place; no application code.

> Phase 01 report: [phases/PHASE-01.md](phases/PHASE-01.md) · feasibility: [research/FEASIBILITY-REPORT.md](research/FEASIBILITY-REPORT.md)

## Phase 01 — Research and Feasibility
- **Objectives:** validate the stack; research WASAPI loopback capture, shared vs exclusive mode, multi-endpoint rendering, Bluetooth A2DP/HFP behaviour and latency, endpoint format negotiation, feedback prevention (never render into the captured endpoint), clock drift between endpoints, resampling options, process-loopback (`ActivateAudioInterfaceAsync` with `AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK`) vs endpoint loopback, existing open-source solutions, virtual-endpoint alternatives (only if user-mode is insufficient).
- **Deliverables:** `docs/research/*.md` with verifiable sources; updated `ARCHITECTURE.md` and `DECISIONS.md`; Phase 02 PoC plan.
- **Acceptance:** each key risk has a documented finding, source, and mitigation; go/no-go recommendation for user-mode approach; .NET target (10 LTS) confirmed against installed SDKs.
- **Dependencies:** Phase 00 approved.

## Phase 02 — Proof of Concept
- **Objectives:** minimal console app: capture system audio (loopback) and render to ≥2 selected output endpoints.
- **Deliverables:** `src/Sonicast.Core`, `src/Sonicast.Cli` (`sonicast list | inspect | start | diagnose`), `tests/Sonicast.Core.Tests`; PHASE-02.md with automated results and manual hardware results.
- **Acceptance:** see [phases/PHASE-02-PLAN.md](phases/PHASE-02-PLAN.md) §10 — audible simultaneous playback on ≥ 2 independent endpoints confirmed by the user; no recursive capture; per-endpoint failure isolation; clean shutdown; no fixed endpoint-count limit. Not dependent on owning 5 Bluetooth headphones.
- **Dependencies:** Phase 01 decisions; SDK prerequisite (D-008).
- **Report:** [phases/PHASE-02.md](phases/PHASE-02.md). Carried into Phase 03+: endpoint re-acquisition (06), ring timestamps and drift actuator (04), −1 dBFS limiter, multichannel downmix.

## Phase 02B — Cross-platform architecture

- **Objectives:** isolate WASAPI/NAudio and Windows ownership from a portable Core while keeping the Windows CLI and its Mirror Mode behavior.
- **Deliverables:** separate Core, backend, host and test project boundaries. Configure hosted Windows/Linux/macOS portable CI and Windows-only deterministic backend and CLI checks.
- **Acceptance:** warning-free Debug and Release builds, preserved audio safety and automated coverage, independent review, and a recorded Windows physical regression checklist. [Phase 02B report](phases/PHASE-02B.md)

## Phase 03 — Production Core Audio Engine
- **Objectives:** device discovery, capture, routing, playback, format conversion, independent per-device output pipelines.
- **Deliverables:** `src/Sonicast.Core` library + unit tests behind audio abstractions.
- **Acceptance:** portable tests green; one failing endpoint does not stop the others; Windows smoke test passes. Software and hardware results are tracked separately.

## Phase 04 — Synchronization and latency compensation
- **Objectives:** opt-in software synchronization, per-device buffering, clock observations, adaptive drift correction and manual calibration.
- **Acceptance:** measured (not estimated) inter-device offset reported with method; drift bounded over a 60-minute run. Measured vs estimated values clearly labelled.

## Phase 05 — Avalonia desktop UI
- **Deliverables:** Windows Avalonia desktop with system and application capture, device selection, live gain and metering, synchronization and calibration, diagnostics, and local settings and tray integration.
- **Acceptance:** warning-free builds and regression tests, keyboard navigation, screen-reader labels, light and dark review, and low idle CPU overhead. Track physical playback and Phase 04 measurements separately. [Phase 05 report](phases/PHASE-05.md)

## Phase 06 — Device lifecycle management
- **Objectives:** hot-plug, Bluetooth reconnect, default-device changes, state recovery, graceful errors.
- **Acceptance:** documented hardware scenarios (unplug/replug, BT power cycle, sleep/resume) pass on real devices.

## Phase 07 — Windows final testing and optimization
- **Objectives:** feature freeze; fix stability defects, measure and reduce resource use, polish the existing screen, and record automated, simulated and physical results separately.
- **Acceptance:** warning-free builds, regression tests for fixed defects, before/after measurements, and release blockers listed. [Report](phases/PHASE-07.md)

## Phase 08 — Windows Beta packaging and release
- **Objectives:** self-contained Windows package, installer, release workflow, license, user documentation, release notes and a public Beta.
- **Acceptance:** install, upgrade and uninstall verified on an isolated Windows machine; publication approved separately. Contributor documents are deferred until outside contributions are invited. [Report](phases/PHASE-08.md)

## Phase 09 — Linux audio backend
- **Objectives:** implement and verify PipeWire endpoint discovery, eligible capture, rendering, and lifecycle handling on supported Linux configurations.

## Phase 10 — macOS audio backend
- **Objectives:** implement and verify Core Audio endpoint discovery, eligible capture, rendering, permissions, and lifecycle handling on supported macOS versions.

## Phase 11 — Cross-platform testing and optimization
- **Objectives:** reliability, audio quality (glitch counting), latency, CPU, memory, thread safety, long-running (≥8h) stability on every platform.

## Phase 12 — Cross-platform packaging and stable release
- **Objectives:** platform-specific packages and the stable release across Windows, Linux and macOS.

## Phase completion protocol
Each phase document in `docs/phases/` must contain: objectives, deliverables, acceptance criteria, task dependencies,
verification commands, test results (actually executed), known limitations, documentation updates.
A phase is **not** complete because code was generated. Hardware-dependent features require physical hardware validation,
recorded separately from automated verification.
