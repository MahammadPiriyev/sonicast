# Performance and Scalability Research (Phase 01, Workstream C)

> Status: research and design only. **No measurements exist yet**: every CPU and memory figure here is an estimate
> with the reasoning shown. Date: 2026-12-12.

The labels are the same as in `SYNCHRONIZATION.md`:
- **[DOC]** documented,
- **[PROP]** proposal,
- **[HYP]** hypothesis,
- **[HW]** hardware-dependent,
- **[EXP]** experimental observation (none).

## 1. Scope

This file covers:
- the resource model as a function of endpoint count N: sessions, threads, CPU, memory, GC, MMCSS;
- the latency against buffer-size trade-off;
- a scalability test plan for real endpoints (1, 2, 3, 5, 8, 10) and simulated ones (more);
- metrics and tools;
- graceful reporting of capacity failures.

Cross-references:
- Bluetooth radio capacity: `BLUETOOTH-SCALABILITY.md`.
- USB bandwidth: `USB-AND-MIXED-DEVICES.md`.
- Rendering model: `MULTI-DEVICE-RENDERING.md`.
- Sync math: `SYNCHRONIZATION.md`.

## 2. Key findings

1. Per-endpoint software cost is expected to be small; the shared resources are the risk. Format conversion, volume
   and a moderate-length sinc resampler are about 10⁶ to 10⁷ multiply-accumulates (MAC) per second per stereo output
   at 48 kHz (**estimated**, §4). The risks are elsewhere:
   - Windows audio engine work per stream, which runs in the audio engine process (`audiodg.exe`), not in Sonicast
     **[HYP]**.
   - Thread scheduling.
   - GC pauses.
   - Bluetooth radio capacity **[HW]**.
2. **A GC pause suspends all managed threads, including audio threads that never allocate** **[DOC]**: ".NET GC must
   stop all the executing threads". A zero-allocation audio path is necessary but not sufficient. Process-wide
   allocation (UI, logging) must also be kept low, and buffer headroom must cover the measured GC pause times.
3. **MMCSS thread cap.** Microsoft's MMCSS documentation lists no thread cap. Steinberg documents a default limit of 32
   MMCSS threads, and a Microsoft Q&A answer acknowledges a cap that has an unpublished registry workaround (§7).
   - Confidence: medium. Treat registration failure as a normal, reportable condition.
4. **`WaitForMultipleObjects` accepts at most `MAXIMUM_WAIT_OBJECTS` handles** **[DOC]**. The value is 64 in the SDK
   headers; that is general knowledge, not quoted on the page we opened. This bounds any single-thread pooled design
   without grouping.
5. **Shared-mode buffer latency is set by the gap between the write and read pointers, not by buffer capacity**
   **[DOC]**. The engine period defaults to 10 ms. Smaller periods exist with `IAudioClient3` if the driver supports
   them, and they increase power use **[DOC]**.
6. **The audio engine can reject work.** `AUDCLNT_E_CPUUSAGE_EXCEEDED` is documented: process-pass time exceeded a
   throttle of 10 to 90 %, 40 % by default **[DOC]**. Device-invalidated and resources-invalidated errors are also
   documented. All are per-output faults, not app faults.
7. **Simulation cannot prove device capacity.** Null or fake sinks validate Sonicast's own scaling (CPU, memory,
   threads, controller stability). They prove **nothing** about Bluetooth radio capacity, USB bandwidth or driver
   behaviour.

## 3. Resource model per endpoint [PROP]

| Resource | Per endpoint | Shared | Notes |
|---|---|---|---|
| WASAPI render session | 1 `IAudioClient` (shared mode, event-driven) + 1 event handle | n/a | The engine-side cost per stream sits in `audiodg.exe` **[HYP]**, so measure it separately. |
| Thread | 1 render thread (option A) or a slot in a pool (option B) | 1 capture thread, 1 control thread | §7 |
| Ring buffer | A read cursor into the shared ring (preferred), or its own ring | 1 canonical ring | §5 |
| Resampler state | Taps history + phase: kilobytes (**estimated**) | Coefficient table can be shared | |
| Controller state | A few doubles | | |
| Health counters | Atomics (underruns, overruns, re-locks, min padding) | | |

## 4. CPU estimates (orders of magnitude only)

**Assumptions:** 48 kHz, stereo, float32. Windowed-sinc polyphase resampler with L taps per output sample per channel.

- **Resampler: 48,000 × 2 × L MAC/s.**
  - L = 32 gives about 3.1 M MAC/s. L = 64 gives about 6.1 M. L = 128 gives about 12.3 M (**estimated**; arithmetic).
  - Assume an effective 1 to 10 GFLOP/s per core for managed code, with or without SIMD (`System.Numerics.Vector`).
    This is a **[HYP]** range, not measured.
  - On that basis one output costs roughly **0.1 to 2 % of one core** (**estimated**).
  - Ten outputs cost roughly **1 to 20 % of one core** (**estimated**). Benchmarks in Phase 02 will replace this
    figure.
- **Format conversion, volume and delay** (cursor offset): about 10 operations per sample, so under 10⁶ per second per
  output (**estimated**). Negligible next to the resampler.
- **Controller and telemetry:** per callback (about 100 per second at a 10 ms period), negligible.
- **Engine-side cost** in `audiodg.exe` (mixing, APOs, engine SRC if `AUTOCONVERTPCM` is used): **unknown**. It must
  be measured per N.
- **Quality and CPU trade-off:** L and the filter design set the stop-band attenuation and transition band. The
  Adriaensen paper notes that fixed-bandwidth resamplers trade bandwidth loss against added delay, as the user
  chooses **[DOC]**. Select L after measuring quality (Phase 02), not before.

## 5. Memory

- **Canonical ring:** 48,000 × 2 × 4 B = **384 KB per second of history** (**estimated**; arithmetic). Its size must
  cover the maximum alignment delay plus jitter headroom. For example, a 2 s window is about 768 KB. The window
  length is a design parameter to set once Bluetooth latency is measured.
- **Shared ring with per-output read cursors** **[PROP]**:
  - Memory is independent of N.
  - The delay line is just the cursor lag, with no copy.
  - The writer never waits. A reader that falls behind the overwrite horizon detects it through sequence counters and
    re-locks, so the fault stays isolated to that output.
  - This is single-writer, multi-reader. Each reader needs its own atomic position published for diagnostics only.
- **Duplicated rings** (one SPSC ring per output): memory is N times the ring. The design is simpler, but it copies
  every frame N times. For N = 10 with 2 s it is about 7.7 MB (**estimated**). That is acceptable, but it is wasteful.
- **Per-output scratch** (resampler in and out blocks): a few periods, so kilobytes (**estimated**).
- **WASAPI endpoint buffers** are allocated by the system. Their size is visible through `GetBufferSize` **[DOC]**.

## 6. GC and managed-runtime considerations

| Fact | Source | Implication |
|---|---|---|
| The GC must stop all executing threads to reclaim objects. | [DOC] .NET Latency Modes | Audio threads are paused by GCs triggered anywhere in the process. |
| `SustainedLowLatency` suppresses foreground generation 2 GCs. It is usable for long periods and gives a larger heap. | [DOC] | A candidate process-wide setting while streaming. Measure its effect. |
| `LowLatency` is for short periods only, and workstation GC only. | [DOC] | Not suitable for multi-hour streaming. |
| dotnet-counters exposes `dotnet.gc.collections`, `dotnet.gc.heap.total_allocated` and `dotnet.gc.pause.time`. | [DOC] | Gives an objective zero-allocation check: the allocated-bytes delta while only audio runs should be about 0. |

Proposal **[PROP]**:
- Preallocate everything at pipeline build. Audio threads use spans over pinned or preallocated arrays.
- No LINQ, closures, boxing, string formatting or logging I/O on audio threads.
- Telemetry goes through lock-free counters read by the UI thread.
- Buffer headroom must be at least the p99.9 GC pause plus scheduling jitter, both measured.
- If GC pauses dominate, the escalation path is a native audio core. That is a decision for maintainer review, not
  for now.

## 7. Threads, MMCSS and contention

**Option A, one thread per endpoint (recommended for the MVP)** **[PROP]**:
- The simplest design, with fault isolation: a stuck driver call blocks one output only.
- Each thread registers with MMCSS ("Pro Audio" or "Audio" task).
- At N = 10 there are about 12 real-time threads, which is fine on typical desktops **[HYP]**.

**Option B, pooled:**
- One or a few threads serve several endpoints, through `WaitForMultipleObjects` (≤ `MAXIMUM_WAIT_OBJECTS` per wait
  **[DOC]**) or the Real-Time Work Queue (RTWQ) API.
- Microsoft recommends RTWQ tagged "Audio" or "ProAudio" for WASAPI apps instead of their own threads, in the
  low-latency article **[DOC]**.
- Pooling reduces thread count. However, one slow driver call can delay the other endpoints served by the same thread,
  and it adds complexity.
- Evaluate it only if Option A shows a scaling problem.

**MMCSS:**
- Tasks and registry values are documented: `SystemResponsiveness`, Priority, Scheduling Category. "High" maps to
  priority 23 to 26 and "is designed for Pro Audio tasks" **[DOC]**.
- No thread cap is documented on the MMCSS or `AvSetMmThreadCharacteristics` pages **[DOC]** (absence).
- Steinberg states that Microsoft limits MMCSS threads to 32 by default, and ships a tool to raise the limit to 64,
  96 or 128 (third-party documentation).
- A 2018 Microsoft Q&A answer confirms that a registry workaround was given to Steinberg but is "not something we share
  publicly". It gives no number. Confidence: **medium** that a per-process or system cap of about 32 exists on
  current Windows.
- Implication: the cap is irrelevant at N ≤ 10. In simulated tests with large N, registration **will likely fail**
  **[HYP]**. The code must continue at normal priority and report "MMCSS unavailable for output X". The UI must never
  advise registry edits.

**Contention:**
- No locks on audio paths.
- The shared ring has a single writer. Readers only read the write index (acquire) and their own cursor.
- Avoid false sharing: pad per-output counters to cache lines.

## 8. Latency against buffer size

- Shared-mode render latency through the endpoint buffer equals the write-read pointer separation **[DOC]**. Sonicast
  keeps the padding target at about 1 to 2 engine periods (**estimated** default: 10 to 20 ms at the 10 ms default
  period **[DOC]**), plus its own ring headroom.
- Smaller periods (`IAudioClient3`) reduce latency, but they:
  - raise CPU wake-ups and power use **[DOC]**,
  - affect every client on that endpoint **[DOC]**, and
  - are irrelevant when a Bluetooth output dominates T.

  Recommendation: use the default period for the MVP, and expose a "low latency" mode later only for all-wired
  setups.
- Robustness margin, the ring headroom, must exceed the worst observed jitter: scheduling, GC and driver. This is
  **set after measurement**.

## 9. Capacity failures and graceful reporting [PROP]

| Signal | Source | Report as |
|---|---|---|
| `AUDCLNT_E_DEVICE_INVALIDATED` / `ENDPOINT_CREATE_FAILED` | `Initialize`, `GetBuffer`, `GetPosition` and others **[DOC]** | "Output X disconnected or reconfigured". The lifecycle flow takes over. |
| `AUDCLNT_E_RESOURCES_INVALIDATED` | **[DOC]** | "Output X stream suspended". Rebuild. |
| `AUDCLNT_E_DEVICE_IN_USE` | **[DOC]**: exclusive use by another app | "Output X is in exclusive use by another application" |
| `AUDCLNT_E_CPUUSAGE_EXCEEDED` | **[DOC]** | "System audio engine overloaded". Suggest fewer outputs or a lower resampler quality. |
| `AUDCLNT_E_SERVICE_NOT_RUNNING` | **[DOC]** | Global error |
| Sonicast underrun or overrun counters, min padding | §4.4 of `SYNCHRONIZATION.md` | "Output X glitching (n/min)" |
| Capture `DATA_DISCONTINUITY` flag | **[DOC]** | "Capture glitch" (global) |
| MMCSS registration failure | `AvSetMmThreadCharacteristics` returns 0 / `GetLastError` **[DOC]** | Warning, degraded priority |
| Bluetooth stutter **downstream** of the host (radio congestion) | **Not visible** to software **[HYP]**: the host keeps consuming. | Only via acoustic check or user report. Do not claim detection. `BLUETOOTH-SCALABILITY.md` may identify indirect signals. |

## 10. Scalability test plan [PROP]

**Fixtures:**

1. **Real endpoints**, N = 1, 2, 3, 5, 8, 10, as available hardware permits. Record each device's transport, driver,
   format and Bluetooth codec, where it is known.
2. **Fake sinks**, N = 1 to 64 and beyond.
   - An in-process `IRenderSink` driven by a QPC-paced waitable timer.
   - Configurable nominal rate, clock skew (±ppm), timing jitter, period size and injected stalls.
   - Deterministic for unit tests through a fake clock.
3. **Optional virtual endpoint.** A third-party virtual cable (VB-CABLE or VAC) on a **developer machine only**, to
   exercise real WASAPI sessions without audible output. It is not a product dependency, and it needs maintainer
   approval because it installs a driver.

**Disclaimer, stated in every report:** fake and virtual sinks validate Sonicast's own CPU, memory, thread and
controller scaling. They **do not** demonstrate Bluetooth, USB or driver capacity.

**Scenarios** (each 10 min, with 2 h soak runs at N = 2 and N = max real):
- steady playback;
- an add or remove storm (add or remove one output every 5 s);
- a forced underrun (stall one sink for 200 ms): the other outputs must remain glitch-free;
- concurrent UI activity (allocation pressure);
- a low-power or battery profile.

**Metrics:**

| Metric | Tool |
|---|---|
| Process CPU % (Sonicast) and `audiodg.exe` CPU % | ETW through WPR, analysed in WPA; `dotnet-counters` (`dotnet.process.cpu.time`) |
| CPU per output | Delta CPU against N (linear fit) |
| Working set, GC heap, allocations/s, GC count and pause | `dotnet-counters` (`System.Runtime`), PerfView |
| Thread count, MMCSS registration success | App telemetry |
| Underruns, overruns, re-locks per output per hour | App telemetry |
| Callback duration p50/p99/max against period | App QPC instrumentation, ETW custom events |
| Drift estimate (ppm), residual software-visible offset (ms) | App telemetry (see `SYNCHRONIZATION.md` §8) |
| Time to start and stop N outputs | App QPC instrumentation |

**Pass criteria:** **set after a baseline measurement** in Phase 02 or 03, then frozen in `docs/TESTING.md`.
Candidate forms (numbers TBD):
- "CPU per added output ≤ X % of one core";
- "zero allocations/s on audio threads";
- "0 underruns in 2 h at N = …";
- "an injected stall on one output causes 0 glitches on the others".

## 11. Risks and mitigations

| Risk | Mitigation |
|---|---|
| Engine-side (`audiodg`) cost grows with N, or `CPUUSAGE_EXCEEDED` errors occur | Measure. Avoid `AUTOCONVERTPCM` when Sonicast already converts. Report clearly. |
| GC pauses cause underruns | Zero-alloc path, `SustainedLowLatency`, headroom set from measured pauses |
| MMCSS cap at large N | Graceful fallback and reporting |
| Resampler CPU higher than estimated | Pick L after benchmarks. SIMD. Shared coefficient tables. |
| Overconfidence from simulation | Disclaimer in reports. Real-device matrix. |

## 12. Recommendation and confidence

- **MVP** (confidence **medium**: estimates are unmeasured):
  - one MMCSS-registered render thread per endpoint, plus one capture thread;
  - a shared canonical ring with per-output cursors;
  - a custom resampler with L chosen by benchmark (_superseded by D-016: actuator chosen in Phase 04 by experiment_);
  - a zero-allocation audio path;
  - `SustainedLowLatency` evaluated during streaming;
  - telemetry counters from day one.
- Revisit pooling (RTWQ) only if measurements at N ≥ 8 show a problem.

## 13. Open questions and experiments

| # | Question | Experiment |
|---|---|---|
| P1 | `audiodg.exe` CPU per added shared-mode stream | WPR/WPA, N = 1 to 10 real or virtual endpoints |
| P2 | Actual MMCSS cap on Windows 11 26xxx | Register threads until failure. Record `GetLastError`. |
| P3 | GC pause distribution with WPF UI active | dotnet-counters and PerfView during a 2 h soak |
| P4 | Resampler CPU and quality against L | Microbenchmarks (BenchmarkDotNet needs approval as a dependency) plus a THD+N and spur analysis |
| P5 | Callback jitter distribution per transport | QPC instrumentation |

## 14. Sources

- .NET GC Latency Modes (updated 2026-03-30): https://learn.microsoft.com/en-us/dotnet/standard/garbage-collection/latency
- dotnet-counters (updated 2026-11-04): https://learn.microsoft.com/en-us/dotnet/core/diagnostics/dotnet-counters
- PerfView (MIT): https://github.com/microsoft/perfview
- Windows Performance Analyzer (updated 2026-07-31): https://learn.microsoft.com/en-us/windows-hardware/test/wpt/windows-performance-analyzer
- Multimedia Class Scheduler Service (updated 2025-07-16): https://learn.microsoft.com/en-us/windows/win32/procthread/multimedia-class-scheduler-service
- AvSetMmThreadCharacteristicsW (updated 2024-11-20): https://learn.microsoft.com/en-us/windows/win32/api/avrt/nf-avrt-avsetmmthreadcharacteristicsw
- Microsoft Q&A, "Windows 10 limits max number (32) of threads with MMCSS" (2018): https://learn.microsoft.com/en-us/answers/questions/2769483/windows-10-limits-max-number-32-of-threads-with
- Steinberg Help, "Error message on Windows: MMCSS priority cannot be set": https://www.steinberg.help/r/error-message-on-windows-mmcss-priority-cannot-be-set (third party; content seen via search summary)
- WaitForMultipleObjects (updated 2025-07-01): https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-waitformultipleobjects
- IAudioClient::Initialize (error codes, buffer semantics; 2025-09-05): https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-initialize
- Low Latency Audio (periods, RTWQ recommendation, power trade-off; 2025-03-26): https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/low-latency-audio
- IAudioCaptureClient::GetBuffer (DATA_DISCONTINUITY): https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudiocaptureclient-getbuffer
- F. Adriaensen, "Controlling adaptive resampling", LAC 2012: https://kokkinizita.linuxaudio.org/papers/adapt-resamp.pdf
