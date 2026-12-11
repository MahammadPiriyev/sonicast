# Sonicast Architecture

> Status: **initial proposal** (Phase 00). To be validated and revised in Phase 01.
> Nothing in this document is implemented yet.

## Goals
- Capture what Windows is playing and render it to N output endpoints simultaneously.
- Keep outputs perceptually in sync despite different device latencies and clocks.
- One failing device must never stop the others.
- Lightweight: local only, user-mode only, low CPU and memory, no background services.

## Non-goals (for now)
- Kernel-mode / virtual audio drivers (only reconsidered if Phase 01 proves user-mode insufficient).
- Network streaming, cloud, accounts, telemetry, databases.
- Per-application routing (possible later via process loopback; evaluated in Phase 01).

## Proposed high-level pipeline

```
 ┌──────────────────────┐
 │ Capture source        │  WASAPI loopback on the "source" endpoint
 │ (shared-mode loopback)│  (or process loopback — Phase 01 decision)
 └──────────┬───────────┘
            │ float32 frames + capture timestamps
            ▼
 ┌──────────────────────┐
 │ Distributor           │  fan-out, one lock-free ring buffer per output
 └───┬────────┬─────────┘
     ▼        ▼        ▼
 ┌────────┐┌────────┐┌────────┐   per-output pipeline (independent thread):
 │Output A││Output B││Output C│   format conversion → resampler (drift control)
 │pipeline││pipeline││pipeline│   → delay line (latency alignment) → volume
 └───┬────┘└───┬────┘└───┬────┘   → WASAPI shared-mode render client
     ▼         ▼         ▼
  Endpoint  Endpoint  Endpoint
```

### Key concerns
| Concern | Initial approach (to validate) |
|---|---|
| Feedback loop | Never render to the endpoint being loopback-captured; enforce in routing validation |
| Format mismatch | Convert to internal float32; resample per output to the device mix format |
| Latency differences | Per-output delay line aligned to the slowest output |
| Clock drift | Monitor ring-buffer fill level; adaptive resampling ratio per output |
| Device lifecycle | `IMMNotificationClient` events → pipeline rebuild for that output only |
| Real-time safety | No allocations, locks, or logging I/O on audio threads; MMCSS "Pro Audio" scheduling |
| UI | WPF + MVVM, view models never touch audio threads directly |

## Proposed solution layout (created from Phase 02 onward)

```
src/
  Sonicast.Core/        # audio engine: discovery, capture, routing, sync (no UI dependencies)
  Sonicast.Poc/         # Phase 02 console proof of concept
  Sonicast.App/         # WPF desktop app (Phase 05)
tests/
  Sonicast.Core.Tests/  # xUnit unit tests against abstractions
```

## Threading model (proposal)
- 1 capture thread (event-driven WASAPI).
- 1 render thread per output (event-driven WASAPI), MMCSS-registered.
- UI thread communicates via immutable state snapshots and commands; no shared mutable state with audio threads except lock-free ring buffers and atomics.

## Open questions (Phase 01)
See [DECISIONS.md](DECISIONS.md) "Open decisions".
