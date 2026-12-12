# Sonicast Roadmap

Every phase follows the completion protocol in [Phase completion protocol](#phase-completion-protocol).
**No phase starts without explicit user approval.**

| Phase | Name | Status |
|---|---|---|
| 00 | Initialization | Complete (commit 07ad667) |
| 01 | Research and Feasibility | Complete — CONDITIONAL GO |
| 02 | Proof of Concept | Implementation complete — hardware validation pending ([PHASE-02.md](phases/PHASE-02.md)) |
| 03 | Core Audio Engine | Not started |
| 04 | Synchronization Engine | Not started |
| 05 | Desktop Application | Not started |
| 06 | Device Lifecycle | Not started |
| 07 | Testing and Optimization | Not started |
| 08 | Packaging | Not started |
| 09 | Open-Source Release | Not started |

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

## Phase 03 — Core Audio Engine
- **Objectives:** device discovery, capture, routing, playback, format conversion, independent per-device output pipelines.
- **Deliverables:** `src/Sonicast.Core` library + unit tests behind audio abstractions.
- **Acceptance:** unit tests green; one failing endpoint does not stop the others; hardware smoke test passes.

## Phase 04 — Synchronization Engine
- **Objectives:** latency measurement, per-device delay buffers, clock drift correction (adaptive resampling), synchronization.
- **Acceptance:** measured (not estimated) inter-device offset reported with method; drift bounded over a 60-minute run. Measured vs estimated values clearly labelled.

## Phase 05 — Desktop Application
- **Objectives:** WPF + MVVM UI: device selection, per-device volume/delay, routing status, system tray.
- **Acceptance:** keyboard accessible, screen-reader labels, light/dark aware, idle CPU near zero.

## Phase 06 — Device Lifecycle
- **Objectives:** hot-plug, Bluetooth reconnect, default-device changes, state recovery, graceful errors.
- **Acceptance:** documented hardware scenarios (unplug/replug, BT power cycle, sleep/resume) pass on real devices.

## Phase 07 — Testing and Optimization
- **Objectives:** reliability, audio quality (glitch counting), latency, CPU, memory, thread safety, long-running (≥8h) stability.

## Phase 08 — Packaging
- **Objectives:** installer, release binaries, GitHub Actions build/test/release workflows.

## Phase 09 — Open-Source Release
- **Objectives:** license decision, CONTRIBUTING, CODE_OF_CONDUCT, public docs, release notes.

## Phase completion protocol
Each phase document in `docs/phases/` must contain: objectives, deliverables, acceptance criteria, task dependencies,
verification commands, test results (actually executed), known limitations, documentation updates.
A phase is **not** complete because code was generated. Hardware-dependent features require physical hardware validation,
recorded separately from automated verification.
