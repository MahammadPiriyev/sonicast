# Phase 03 synthetic benchmark

## Method

Paired sequential runs on the same Debian 13 x64 cloud workspace, .NET SDK 10.0.405 / runtime 10.0.16, 9 logical CPUs visible, 9.7 GiB RAM. Identical harness source against baseline `eeba78c` and the Phase 03 implementation. Release, `DOTNET_TieredCompilation=0`, 48 kHz stereo, fixed 480-frame blocks. See the [reproduction instructions](../../tools/Sonicast.Core.Benchmarks/README.md). Compute is median of three 8,000-block trials after warmup; paced is one 3 s window per count after 0.5 s startup. This is shared-cloud timing, not a real-time driver benchmark. Mframes/s is aggregate endpoint-frame throughput, not unique input-frame throughput.

| Synthetic outputs | Compute Mframes/s | Compute p99 µs per batch | Paced process CPU ms | Startup managed B (calling thread) |
|---:|---:|---:|---:|---:|
| 1 | 158.27 → 181.01 | 3.68 → 3.84 | 51.80 → 57.91 | 789,104 → 785,448 |
| 2 | 162.59 → 181.25 | 9.95 → 18.19 | 94.41 → 68.67 | 797,296 → 789,840 |
| 3 | 161.88 → 182.75 | 22.64 → 26.98 | 86.35 → 75.92 | 805,688 → 794,456 |
| 5 | 163.83 → 184.01 | 32.30 → 57.41 | 96.77 → 114.98 | 822,560 → 803,776 |
| 8 | 163.48 → 179.28 | 48.69 → 87.97 | 187.04 → 152.38 | 847,736 → 817,624 |
| 10 | 157.73 → 187.30 | 52.44 → 91.95 | 384.72 → 147.94 | 864,672 → 827,008 |
| 32 | 164.73 → 184.78 | 156.52 → 252.00 | 688.54 → 344.59 | 1,049,576 → 928,840 |
| 64 | 162.20 → 184.98 | 326.99 → 403.07 | 557.95 → 749.54 | 1,318,656 → 1,077,088 |

- Compute had **0 measured managed bytes** on the calling thread at every count, before and after, with 2,400 frames buffered and 0 drops, underruns and overruns. Median throughput increased 9.7–18.8% in this pair. Tails worsened in every paired count; at 64, median batch time fell 182.51→145.96 µs but p99 rose 326.99→403.07 µs. This does not prove better deadline jitter. Benchmark across multiple runs on a quiet production-like machine before drawing device conclusions.
- The short paced sweep had no drops, underruns, overruns or endpoint faults before or after. At 64, 3.073→3.076 Mframes/s and 2,400–2,880 frames of ring occupancy at the end of both runs. Process-wide allocations in the measured window were 83,440 B in both runs (includes test harness and runtime activity). RSS change was approximately +636→+640 KiB, not a leak test. The measured calling-thread startup allocation was **241,568 B lower** (18.3%). One buffer payload of 3,840 B is avoided per matching stereo sink at this test size; threads and second buffers remain necessary for independent or remapped endpoints.
- Paced CPU varied in both directions; 64 used more CPU in the 3 s sample even as the compute-only median CPU fell from 1,512.29 ms to 1,325.53 ms. The timed compute benchmark uses separate source/destination spans on purpose for API-compatible comparisons, not the actual production in-place path. The paced benchmark exercises the production pipeline. Simulated scheduling, buffer geometry and CLR behavior do not model Bluetooth or Windows WASAPI.

## Bounded paced stress: 64 simulated outputs, 30 seconds

| Metric | Baseline | Phase 03 |
|---|---:|---:|
| Aggregate endpoint frames delivered | 91,471,680 | 92,205,600 |
| Process CPU time | 6.223 s | 6.144 s |
| Managed allocation in measured process window | 96,720 B | 83,424 B |
| Approximate live managed memory change | +95.9 KiB | +80.1 KiB |
| RSS change | +732 KiB | +628 KiB |
| Final occupancy range | 8,880–20,880 frames | 2,400–2,880 frames |
| Underrun episodes | 5 | 0 |
| Overruns, drops, endpoint faults, stop problems | 0 | 0 |
| Stop | 16.71 ms | 16.43 ms |

The stress runs were sequential but not alongside identical scheduler load. Fake-sink wake p99 ranged about 9.62→1.38 ms. Treat the differences in CPU and underruns as observed sample results, not proof of runtime improvement, indefinite stability, physical acoustic performance or 64-device support.
