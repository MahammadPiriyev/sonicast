# Phase 04 synchronization benchmarks

## Deterministic virtual time

Run the built xUnit executable with `-class '*Synchronization.*' -showLiveOutput`. The continuous model uses nominal 48 kHz, capture skew +92 ppm, independent output skew −350 to +409 ppm, distinct known downstream delays, ±0.15 ms clock noise and queue jitter, plus a temporary 2 s stall and reset. It measures projected inter-output phase spread using the known model, not hardware or the Phase 04 WASAPI path.

| Outputs | Virtual duration | First spread below 0.5 ms | Steady projected p99 spread |
|---:|---:|---:|---:|
| 2 | 180 s | 1 s | 0.0120 ms |
| 3 | 180 s | 2 s | 0.0208 ms |
| 5 | 180 s | 8 s | 0.0250 ms |
| 8 | 180 s | 8 s | 0.0250 ms |
| 10 | 180 s | 8 s | 0.0250 ms |
| 32 | 180 s | 8 s | 0.0251 ms |
| 64 | 3600 s | 9 s | 0.0251 ms |

At 64: initial 3.8652 ms; max 3.8980 ms; post-100 s mean 0.0239 ms; p95 0.0251 ms; maximum drift estimation error 4.68 ppm, peak absolute correction 1600 ppm, no queue left the modeled safe window, all endpoints ended software-locked. Zero measured hot-loop managed allocation in the controller test. Passing this 60 virtual minute run does not pass the 60-minute acoustic hardware gate.

A separate **production ring + fractional reader** virtual test uses 3 independent render schedules, 5 ms capture packets with up to ±0.3 ms schedule jitter, 65 virtual seconds, 250 ms controller sampling and known downstream offsets. Raw staircase observations produced projected p95 **3.9375 ms**, max **4.0775 ms**; using the same causal capture phase math as integration produced p95 **0.0168 ms**, max **0.0215 ms**. Zero underruns, overruns or drops in both passes. This separate fixture still models timing and offsets; app scheduling is not exactly the same and neither test measures a DAC or real software presentation time.

## Real wall-time synthetic measurements

Debian 13 x64 Linux host, 9 logical CPUs, .NET 10.0.405. Compare `--phase04=off` and `--phase04=on` using the [harness README](../../tools/Sonicast.Core.Benchmarks/README.md). Compute trials use a deliberately fractional +1200 ppm input, with 48 kHz, 480-frame stereo blocks. At N=64, the median throughput was **172.15 → 37.88 million aggregate endpoint frames/s**, median compute CPU **1.426 → 6.480 s** per 245.76 million frame trial, p95 batch wall time **278 → 998 µs**, p99 **462 → 1303 µs**. No measured allocation on the benchmark thread, under/overruns or drops in either mode at any count. This is the cost of the cubic hot path; it still has ~12.3× throughput headroom over 64×48 kHz in the sequential synthetic compute test, not a hardware scheduling guarantee.

A **final paired 12 s paced** run with 64 silent synthetic sinks used injected clocks −500 to +484 ppm. Software sync was the only toggle. The process CPU observation varied with the realized fake scheduler cadence and is not evidence of CPU savings.

| Metric, 64 synthetic outputs | Legacy | Sync |
|---|---:|---:|
| Aggregate rendered frames/s | 3.046 M | 3.077 M |
| Process CPU time | 3.513 s | 3.238 s |
| Startup managed bytes (caller thread) | 1,080,560 | 1,181,944 |
| Managed allocated bytes (measured process window) | 83,408 | 83,448 |
| Approximate managed live memory change | +80.1 KiB | +87.8 KiB |
| RSS change | +700 KiB | +856 KiB |
| Final raw ring fill across outputs | 6,960–12,480 frames | 2,318–2,793 frames |
| Final per-output correction range | not enabled | −992 to +575 ppm |
| Underruns, overruns, drops, faults, stop problems | 0 | 0 |

The earlier paired 3 s sweep across all counts also reported no XRuns, drops or endpoint faults, but preceded the final controller integration. The 12 s run measures bounded sustained wall time, not a long soak or physical latency. Startup cost includes the fixed windows per endpoint; observed RSS/managed deltas include the harness and runtime and are not a leak test.

## Phase 04 final — Windows measurements

Windows 11 Pro (build 26300) laptop, .NET 10.0.405, Release, `DOTNET_TieredCompilation=0`, quiet machine. Synthetic sinks only; no audio device.

**Limiter** (`--limiter`, 48 kHz stereo, 480-frame blocks, median of 3 trials, 0 bytes allocated):

| Stage | ns per frame |
|---|---:|
| map + −1 dBFS clamp (before) | 3.66 |
| map + limiter, signal below the ceiling | 14.90 |
| map + limiter, signal 3 dB above the ceiling | 16.78 |

At 48 kHz that is about 0.8 ms of CPU per second per endpoint, or roughly 5 % of one core for 64 endpoints.

**Synchronization overhead** (3 s per paced scenario, compute median of 3 trials):

| Endpoints | Sync | Compute frames/s | Batch p95 / p99 | Paced CPU (3 s) | Paced under/over/drop | Paced correction range |
|---:|---|---:|---:|---:|---:|---:|
| 8 | off | 278.3 M | 15 / 15 µs | 31 ms | 0/0/0 | — |
| 8 | on | 60.9 M | 72 / 76 µs | 188 ms | 0/0/0 | −4931 … +3800 ppm |
| 64 | off | 292.4 M | 109 / 202 µs | 562 ms | 0/0/0 | — |
| 64 | on | 54.4 M | 812 / 1102 µs | 1391 ms | 0/0/0 | −684 … +4077 ppm |

The 3 s paced window includes start-up convergence, so the correction range shows the initial slew towards ±5000 ppm, not steady-state drift. Sync at 64 endpoints still leaves about 17× compute headroom over 64 × 48 kHz. These are CPU figures, not device or acoustic latency.

## Phase 04 final — virtual scenario matrix

`Synchronization/SyncScenarioMatrixTests` runs the production ring, adaptive reader and synchronizer on independent virtual device clocks (±300 ppm, source −150/0/+150 ppm, 10 ms nominal callbacks with jitter), using the engine's own alignment plan. Skew is the spread of the source position presented by the live endpoints at the same instant. **Simulated, not hardware.**

| Scenario | n | p50 | p95 | p99 | max (ms) | Lock | Under / Over |
|---|---:|---:|---:|---:|---:|---:|---:|
| mixed | 2 | 0.062 | 0.210 | 0.240 | 0.280 | 100 % | 0/0 |
| mixed | 3 | 0.119 | 0.260 | 0.311 | 0.345 | 100 % | 0/0 |
| mixed | 5 | 0.164 | 0.276 | 0.322 | 0.433 | 100 % | 0/0 |
| mixed | 8 | 0.204 | 0.303 | 0.345 | 0.362 | 100 % | 0/0 |
| mixed | 10 | 0.205 | 0.332 | 0.403 | 0.447 | 100 % | 0/0 |
| mixed | 32 | 0.280 | 0.388 | 0.456 | 0.497 | 100 % | 0/0 |
| mixed | 64 | 0.314 | 0.415 | 0.470 | 0.503 | 100 % | 0/0 |
| drift extremes, source +150 ppm | 7 | 0.190 | 0.293 | 0.330 | 0.391 | 100 % | 0/0 |
| Bluetooth-like 8 ms callback jitter | 5 | 0.223 | 0.342 | 0.380 | 0.420 | 100 % | 0/0 |
| wired 5 ms vs Bluetooth 250 ms (calibrated) | 2 | 0.076 | 0.211 | 0.305 | 0.355 | 100 % | 0/0 |
| loopback silence 3 s | 5 | 0.159 | 0.274 | 0.315 | 0.358 | 100 % | 5/0 |
| source jump 2.5 s | 5 | 0.144 | 0.242 | 0.276 | 0.313 | 100 % | 0/5 |
| one endpoint stalls 1.8 s | 5 | 0.174 | 0.277 | 0.302 | 0.331 | 100 % | 0/1 |
| two endpoints fail mid-run | 6 | 0.140 | 0.278 | 0.348 | 0.395 | 100 % | 0/0 |
| manual 20 ms trim corrects a calibration error | 3 | 0.093 | 0.212 | 0.262 | 0.291 | 100 % | 0/0 |
| low-latency, wired only | 3 | 0.012 | 0.132 | 0.151 | 0.158 | 100 % | 0/0 |
| 65 virtual minutes, ±200 ppm | 3 | 0.116 | 0.240 | 0.301 | 0.400 | 100 % | 0/0 |

Long run: maximum correction 627 ppm (limit 5000), quarterly mean skew within 0.1 ms (no accumulation). Video mode reported 316.00 ms against 315.98 ms modelled. Under/overruns in the table are the intended recoveries from the injected faults.

Modelled limits, not covered by alignment:
- Alignment uses each endpoint's device buffer, not its render request size. Two endpoints with equal buffers but 10 ms and 20 ms callback periods are offset by about 10 ms (characterised by a test). Shared mode normally uses one 10 ms period, so this matters mainly in low-latency mode with mixed periods.
- An overrun is per reader. A source jump just below some readers' threshold (1.6 s in the model) leaves those readers slewing back at ≤ 5000 ppm for minutes while the others resync at once.
