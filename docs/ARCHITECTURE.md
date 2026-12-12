# Sonicast Architecture

> Status: **Phase 01 design** (research-backed, not yet implemented). Hardware-dependent parts are provisional.
> Decisions: [DECISIONS.md](DECISIONS.md) D-007…D-025. Evidence: [research/](research/). Feasibility: [research/FEASIBILITY-REPORT.md](research/FEASIBILITY-REPORT.md).

## Goals
- Capture what Windows plays and render it to **N** independently accessible render endpoints at once. There is no fixed limit on N.
- Keep outputs perceptually aligned despite different latencies and independent clocks.
- Failure isolation: one slow, failing or disconnected endpoint never stops the others.
- Lightweight, local, user-mode, driverless.

## Non-goals (current)
Kernel/virtual drivers, network streaming, cloud/telemetry, per-application routing UI, channel-pair routing (deferred, D-019), LE Audio/Auracast-specific features (D-022).

## Core concept: the render endpoint
The routable unit is a **Windows render endpoint** (MMDevice ID), not a connector or device category (D-012).
- A splitter shares one endpoint, so it is not independently controllable.
- One headset can expose several endpoints, grouped by ContainerId.
- Transport/category is optional metadata, and `Unknown` endpoints are still routable.

Model fields are split into three kinds:
- **OS-provided:** ID, name, state, form factor, mix format, ContainerId, StableId.
- **Inferred:** transport, category.
- **Runtime:** latency (estimated vs measured), buffer, session, sync and error state.

See [research/ENDPOINT-ABSTRACTION.md](research/ENDPOINT-ABSTRACTION.md).

## Pipeline

```
 ┌──────────────────────────────┐
 │ Capture source                │ primary: process loopback, EXCLUDE Sonicast's own process tree (D-009)
 │                               │ fallback: endpoint loopback of a non-target source endpoint
 └──────────────┬───────────────┘
                │ float32 frames @ capture mix format + QPC timestamps
                ▼
 ┌──────────────────────────────┐
 │ Canonical stream / timeline   │ shared QPC timeline (D-017)
 └──────────────┬───────────────┘
                ▼
 ┌──────────────────────────────┐
 │ Broadcast ring (1 writer)     │ preallocated; per-endpoint read cursors; drop-oldest per reader (D-014)
 └───┬──────────┬──────────┬────┘
     ▼          ▼          ▼          … N (dynamic)
 ┌────────┐ ┌────────┐ ┌────────┐
 │Pipeline│ │Pipeline│ │Pipeline│  per endpoint, own thread (MMCSS "Audio"):
 │   A    │ │   B    │ │   C    │  read cursor (= delay offset) → channel map → gain
 └───┬────┘ └───┬────┘ └───┬────┘  → [Phase 04: drift control, D-016] → WASAPI shared-mode
     ▼          ▼          ▼         event-driven render (AUTOCONVERTPCM | SRC_DEFAULT_QUALITY)
  Endpoint   Endpoint   Endpoint     + health state machine & watchdog (D-015)
```

## Key rules
| Concern | Rule | Ref |
|---|---|---|
| Recursive capture | EXCLUDE(self) process loopback; with endpoint loopback, the source endpoint is never a target | D-009, D-010 |
| Doubling on native endpoint | The native endpoint (PoC: Windows default render endpoint, Console/Multimedia role) is excluded from targets unless the user opts in; a running target that becomes default is muted and reported | D-010 |
| HFP switching | Never open microphones; never use the `Communications` stream category | D-018 |
| Real-time safety | No allocations, blocking locks, LINQ, logging I/O or exceptions on audio threads | `docs/CODING-STANDARDS.md` |
| Device count | No constants limiting N; capacity reported at runtime | D-013 |
| Latency labels | Exactly three labels: `Estimated (OS-reported)` (API-derived), `Measured` (acoustic, with method and n), `User-calibrated` (manual offset) | D-017 |

## Device lifecycle
`IMMNotificationClient` events are marshalled off the callback thread to a control thread. Each endpoint pipeline runs the following state machine:

`Idle → Opening → Running → Faulted(reason) → Recovering → Running | Removed`

- `AUDCLNT_E_DEVICE_INVALIDATED` affects only that pipeline.
- A default-device change re-validates the feedback rules.

See [research/DEVICE-LIFECYCLE.md](research/DEVICE-LIFECYCLE.md).

## Threading model
- 1 capture thread.
- 1 render thread per endpoint.
- 1 control thread for notifications, commands and diagnostics.
- The UI (Phase 05) talks to the engine only through commands and immutable state snapshots.

## Solution layout (from Phase 02)
```
src/
  Sonicast.Core/          # engine: endpoint catalog, capture, ring, pipelines, lifecycle (no UI deps)
  Sonicast.Cli/           # Phase 02 console PoC: list | inspect | start | diagnose
  Sonicast.App/           # WPF app (Phase 05)
tests/
  Sonicast.Core.Tests/    # xUnit v3: ring, channel map, routing rules, fake endpoints
```

## Synchronization roadmap
- **Phase 02:** measure drift and OS-reported latency only.
- **Phase 04:**
  - delay faster endpoints to the slowest one;
  - drift correction, with the actuator chosen by experiment (RATEADJUST or our own resampler);
  - manual per-endpoint offsets;
  - latency policy.
- **Later:** automatic acoustic calibration.

See [research/SYNCHRONIZATION.md](research/SYNCHRONIZATION.md).
