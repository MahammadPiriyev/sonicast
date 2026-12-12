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
