# Phase 02 — Proof of Concept: implementation plan

**Status: EXECUTED in Phase 02** — see [PHASE-02.md](PHASE-02.md) for the actual implementation and deviations (D-026…D-032).
Decisions: D-007…D-025. Evidence: `docs/research/`. Tests: `docs/TESTING.md`.

## 1. Objectives
A minimal console application that:
- enumerates render endpoints;
- captures eligible system audio without recursion;
- renders it simultaneously to a **dynamic list** of selected endpoints, each through an independent pipeline;
- provides start/stop and diagnostics;
- releases resources cleanly.

It also resolves the experiment-gated questions X-1…X-3 (DECISIONS.md).

## 2. Prerequisites (manual, by the user)
1. **SDK** (D-008). Recommended: install the .NET 10 SDK.
   ```powershell
   winget install Microsoft.DotNet.SDK.10
   dotnet --list-sdks      # expect a 10.0.x entry
   ```
   Alternative: no install; use SDK 11 with `global.json` Option A.
3. **Hardware for the acceptance test.** **Sonicast itself must render to ≥ 2 endpoints.** Because the Windows default output is the *native* endpoint and is excluded from targets by default (D-010), plan for one of these:
   - (a) **3 endpoints:** set the Windows default output to one nobody listens to (for example HDMI/display audio, or a spare USB adapter), and target the other two, for example AirPods Pro + built-in speakers. This machine currently has only 2 active render endpoints, so a third must be connected.
   - (b) **Internal test source:** `--source tone` (no system capture, no native endpoint) on any 2 endpoints. This proves fan-out but not capture.
   - (c) `--allow-native` with 2 endpoints, accepting audible doubling on the default endpoint.

   Acceptance requires (b) **and** one of (a) or (c). The endpoint-loopback fallback also needs 3 endpoints, because its source can never be a target.

## 3. Solution structure
```
Sonicast.slnx
global.json                      # D-008 Option B (or A)
Directory.Build.props            # Nullable, LangVersion latest, TreatWarningsAsErrors (Release), AnalysisLevel
Directory.Packages.props         # central package management, exact versions
src/Sonicast.Core/               # net10.0-windows class library
  Endpoints/   EndpointInfo, EndpointCatalog (IEndpointCatalog), Transport (optional, may be Unknown)
  Capture/     ICaptureSource, ProcessLoopbackCapture, EndpointLoopbackCapture, TestToneSource (sine + 1 Hz click)
  Routing/     RoutingPlan, FeedbackGuard (R1–R5, R8; native-endpoint rule folded in)
  Buffers/     BroadcastRing (single writer, N cursors, drop-oldest), ChannelMapper
  Rendering/   IRenderSink, EndpointPipeline (thread, state machine, watchdog), WasapiRenderSink
  Diagnostics/ PipelineStats (lock-free counters), DriftProbe (GetPosition vs QPC), Snapshot
  Engine/      SonicastEngine (start/stop, lifecycle via IMMNotificationClient → control thread)
src/Sonicast.Cli/                # net10.0-windows console app (assembly name: sonicast)
tests/Sonicast.Core.Tests/       # xUnit v3
```
Interfaces (`IEndpointCatalog`, `ICaptureSource`, `IRenderSink`) isolate NAudio (D-011), so tests can use fakes.

## 4. Packages (exact pins; re-verify versions on nuget.org at Phase 02 start)
| Package | Version (verified 2026-12-12) | Project | License |
|---|---|---|---|
| NAudio.Core | 3.3.0 | Core | MIT |
| NAudio.Wasapi | 3.3.0 | Core | MIT |
| xunit.v3 | 4.0.4 | Tests | Apache-2.0 |
| xunit.runner.visualstudio | 4.0.2 | Tests | Apache-2.0 |
| Microsoft.NET.Test.Sdk | latest stable at Phase 02 start (to verify) | Tests | MIT |

No other packages. CLI parsing uses a hand-written parser (four commands), not System.CommandLine. Logging is a minimal console/file logger on the control thread only.

## 5. CLI (preliminary)
```
sonicast list [--all]                       # render endpoints: index, short ID, name, state, form factor, mix format, default/native flags, container group
sonicast inspect <endpoint>                 # full properties of one endpoint (OS-provided vs inferred labelled)
sonicast start --targets <e1>[,<e2>,...]    # any number of targets; <e> = index or ID prefix
              [--source process|endpoint:<e>|tone] [--allow-native] [--volume <e>=<0..1>]... [--offset <e>=<ms>]...
              [--duration <s>] [--stats <s>]
sonicast diagnose [--seconds <s>]           # environment + capture-scope probe (E-CAP-1 helper); never run while `start` is active (single instance, R7)
```
Rules:
- `start` validates the routing with FeedbackGuard. It rejects the endpoint-loopback source as a target and rejects native endpoints unless `--allow-native` is given.
- The command prints the reason for every rejection.
- `Ctrl+C` stops gracefully.
- Exit codes: 0 = ok, 2 = invalid routing, 3 = no usable endpoint, 4 = capture failure.

## 6. Implementation steps and file ownership

| # | Task | Owned files | Depends on |
|---|---|---|---|
| 1 | Solution skeleton, props, `global.json`, build/test green; E-LIB-1 | root files, `*.csproj` | prerequisites |
| 2 | Endpoint catalog + `list`/`inspect` | `Core/Endpoints/*`, `Cli/Commands/List*,Inspect*` | 1 |
| 3 | BroadcastRing, ChannelMapper, FeedbackGuard + unit tests | `Core/Buffers/*`, `Core/Routing/*`, matching tests | 1 |
| 4 | Capture (process loopback + endpoint loopback fallback); E-CAP-1 harness | `Core/Capture/*` | 2 |
| 5 | EndpointPipeline + WasapiRenderSink + stats/drift probe | `Core/Rendering/*`, `Core/Diagnostics/*` | 3, 4 |
| 6 | Engine, lifecycle (remove/fail isolation), `start`/`diagnose` | `Core/Engine/*`, `Cli/*` | 5 |
| 7 | Tests with fake endpoints (N = 1…64), leak test | `tests/**` | 3, 5 |
| 8 | Review of audio-thread code, disposal, concurrency | read-only | 6, 7 |

Concurrency rules:
- At most 3 workers at a time.

## 7. Key technical approach
- **Enumeration:** `MMDeviceEnumerator.EnumerateAudioEndPoints(Render, Active)`, plus not-present endpoints for `list --all`. Properties come from the documented PKEYs. Transport is inferred and may be `Unknown`.
- **Capture source selection:**
  - Default is process loopback EXCLUDE(own PID), behind a runtime OS check.
  - Fallback is endpoint loopback on `--source endpoint:<e>`.
  - The endpoint-loopback loop uses a timeout so that it survives silence.
- **Fan-out:**
  - The capture thread converts to float32 and writes into BroadcastRing, timestamped with QPC.
  - The ring is sized for at least 2 s.
  - Each pipeline owns a cursor.
  - A slow pipeline is overrun with drop-oldest; the overrun counter increments and the writer never blocks.
- **Native-endpoint behaviour (D-010):**
  - At start, the default render endpoint (Console/Multimedia role) is rejected as a target unless `--allow-native` is given.
  - If a running target becomes the default, its pipeline is muted and reported as `Native`, and the other pipelines continue.
  - Recursion (HW-FN-08) can only occur with `--source endpoint:<e>`. That case is rejected by R1 with exit code 2.
- **Capture format:** request float32 stereo at 48 kHz from process loopback and log the accepted format (E-CAP-3). The endpoint-loopback fallback uses the endpoint mix format (`GetMixFormat`).
- **Pipelines:**
  - One thread per endpoint (MMCSS "Audio"; registration failure is non-fatal and reported).
  - Event-driven shared-mode `IAudioClient` with `AUTOCONVERTPCM | SRC_DEFAULT_QUALITY`.
  - Sonicast handles channel mapping (stereo to the endpoint channel mask) and software gain.
  - An optional static offset is applied by cursor lag.
  - Stream category is never `Communications`.
- **Format conversion:** Windows converts rate and format (D-016). Sonicast converts layout and gain.
- **Feedback prevention:** FeedbackGuard rules (D-010) run at start and again on every default-device change.
- **Buffers:** preallocated, so steady-state audio threads make zero allocations. This is verified by an allocation-counter test that uses `GC.GetAllocatedBytesForCurrentThread`.
- **Errors and lifecycle:**
  - A device invalidation moves that pipeline to `Faulted`, and the others continue.
  - Hot-add during playback is out of scope; a restart is required.
  - A removed endpoint is reported.
  - **Deferred to Phase 03+:** watchdog, `Recovering` state, automatic re-acquisition.
- **Logging:** happens only on the control thread. Audio threads write lock-free counters, which the control thread snapshots.
- **Diagnostics (`--stats`):**
  - per endpoint: state, mix format, frames written, underruns, overruns, padding (ms), and `GetStreamLatency` (labelled *OS-reported*);
  - drift estimate in ppm (labelled *estimated*);
  - per process: CPU %, working set, thread and handle counts.
- **Cancellation and disposal:**
  - `CancellationToken` flows to every thread.
  - Shutdown order: stop capture, then signal pipelines, join threads with a timeout, dispose clients, and release COM objects.
  - A `using`-based ownership graph is documented per class.

## 8. Automated tests (minimum)
- BroadcastRing: wrap-around, multiple readers, drop-oldest accounting, no allocation after warm-up.
- ChannelMapper: mono, stereo, 5.1 and 7.1 masks.
- FeedbackGuard: rules R1–R5 and R8 (source as target, native endpoint without opt-in, sibling warning, re-validation on default change, start gate, duplicate target, empty target list). R6/R7/R9/R10 are verified by review.
- Engine with fake capture and fake sinks (no MMCSS registration): N = 1, 2, 3, 5, 8, 10, 64; one sink throws or stalls while the others keep receiving data.
- Start/stop 100× with fakes: thread count returns to baseline.

## 9. Physical verification (manual; all `PENDING` until done)
| Order | Test | Purpose |
|---|---|---|
| 0 | HW-SAFE-00 | Safety gate (low volume, no in-ear devices for feedback tests) |
| 1 | HW-CAP-01 (E-CAP-1), HW-CAP-02 | Process-loopback EXCLUDE scope; own-render exclusion |
| 2 | HW-POC-01 and HW-POC-02 | **Phase 02 acceptance:** ≥ 2 Sonicast-rendered endpoints simultaneously (test tone, then system capture) |
| 3 | HW-FN-07, HW-FN-08 | Feedback prevention |
| 4 | HW-BT-02 (+ E3) | 2 Bluetooth headphones on Intel SST, if a 2nd headphone is available |
| 5 | HW-FN-04, HW-FN-06, HW-FN-14 | Leaks, removal, partial failure |
| 6 | HW-FN-01…03 | Format diversity, if devices permit |

## 10. Acceptance criteria
- `dotnet build -c Release -warnaserror` and `dotnet test` pass. Exact output is recorded in PHASE-02.md.
- `sonicast list` shows all active render endpoints, and there is no fixed limit on the target count in code (reviewed).
- **Physical:** audible simultaneous playback on ≥ 2 endpoints **rendered by Sonicast**, confirmed by the user: HW-POC-01 (`--source tone`) and HW-POC-02 (system capture, setup (a) or (c) in §2).
- No recursive capture or audible feedback in HW-FN-08, confirmed by the user.
- One failing or removed endpoint does not stop the others (fake-sink test plus at least one physical removal).
- Clean shutdown: no hung threads, and the handle count after 50 start/stop cycles is within ±5 % of the baseline.
- Review verdict is APPROVE or APPROVE WITH CHANGES, with findings resolved.
- Phase 02 completion does **not** depend on owning 5 Bluetooth headphones or 10 devices.

## 11. Commands (proposed)
```powershell
dotnet --list-sdks
dotnet build Sonicast.slnx -c Release -warnaserror
dotnet test Sonicast.slnx -c Release --filter "Category!=Hardware"
dotnet run --project src/Sonicast.Cli -c Release -- list
dotnet run --project src/Sonicast.Cli -c Release -- inspect 2
dotnet run --project src/Sonicast.Cli -c Release -- diagnose --seconds 10
dotnet run --project src/Sonicast.Cli -c Release -- start --targets 1,2 --stats 5
```

## 12. Risks
- The 2nd A2DP sink may be refused (X-2). In that case Phase 02 acceptance uses a non-BT second output, and BT multi-sink becomes a documented hardware finding.
- NAudio API churn, mitigated by exact pins and the interface layer.
- The EXCLUDE scope may differ from expectations (X-1), or process-loopback activation may fail. The fallback is endpoint loopback of a dedicated source endpoint, which needs 3 physical endpoints for the 2-target acceptance. If neither works, record a NO-GO finding for that capture mode and let the user decide.
