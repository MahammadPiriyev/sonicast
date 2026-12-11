# Sonicast Roadmap

Every phase follows the completion protocol in [Phase completion protocol](#phase-completion-protocol).
**No phase starts without explicit user approval.**

| Phase | Name | Status |
|---|---|---|
| 00 | Initialization | Complete — awaiting approval for 01 |
| 01 | Research and Feasibility | Not started |
| 02 | Proof of Concept | Not started |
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

## Phase 01 — Research and Feasibility
- **Objectives:** validate the stack; research WASAPI loopback capture, shared vs exclusive mode, multi-endpoint rendering, Bluetooth A2DP/HFP behaviour and latency, endpoint format negotiation, feedback prevention (never render into the captured endpoint), clock drift between endpoints, resampling options, process-loopback (`ActivateAudioInterfaceAsync` with `AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK`) vs endpoint loopback, existing open-source solutions, virtual-endpoint alternatives (only if user-mode is insufficient).
- **Deliverables:** `docs/research/*.md` with verifiable sources; updated `ARCHITECTURE.md` and `DECISIONS.md`; Phase 02 PoC plan.
- **Acceptance:** each key risk has a documented finding, source, and mitigation; go/no-go recommendation for user-mode approach; .NET target (10 LTS) confirmed against installed SDKs.
- **Dependencies:** Phase 00 approved.

## Phase 02 — Proof of Concept
- **Objectives:** minimal console app: capture system audio (loopback) and render to ≥2 selected output endpoints.
- **Deliverables:** `src/Sonicast.Poc` console app; manual hardware test report.
- **Acceptance:** audible simultaneous playback on at least two physical endpoints (one Bluetooth if available) verified manually; no feedback loop; clean shutdown with no leaked handles.
- **Dependencies:** Phase 01 decisions.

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
