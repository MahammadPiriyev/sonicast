# Portable Core benchmark

No audio device, external package, or real samples are used. Run in Release from the repository root, on a quiet machine, with .NET SDK selected from `global.json`:

```bash
dotnet build tools/Sonicast.Core.Benchmarks -c Release -warnaserror
DOTNET_TieredCompilation=0 dotnet tools/Sonicast.Core.Benchmarks/bin/Release/net10.0/Sonicast.Core.Benchmarks.dll 3 > phase03-run.jsonl
```

Use PowerShell's `$env:DOTNET_TieredCompilation = '0'` before running on Windows. Command argument is the measured seconds per paced scenario (default 3, accepted range 1–120). An optional second argument selects one count from the matrix, e.g. `30 64` for a 30-second, 64-endpoint stress scenario. Without a second argument, a 30-second sweep takes roughly four minutes. For a before/after, place the exact same tool source in a clean, separate checkout at each revision, use the same runtime, settings, and host, and run sequentially. Keep the result files outside the worktrees. Compute scenarios each run three trials; compare medians of trials, and repeat the whole sweep if timing differences are small.

- **Compute:** 48 kHz stereo, 480-frame blocks; one shared ring and one independent reader per simulated endpoint. 3,000 warm-up blocks followed by 8,000 measured blocks in each trial. Each block writes once, then reads and applies channel mapping/gain once per endpoint on the same thread. Delivered endpoint frames per second, current-thread managed bytes, total process CPU time, and per-batch p50/p95/p99 wall time are reported. These wall times measure compute, not acoustic latency. CPU is OS process time, which can be coarse for short trials.
- **Paced:** A real Sonicast engine, a synthetic tone, and one paced non-audible fake sink per endpoint. The 500 ms startup interval is excluded from frame/counter deltas. The tool checks startup, fault-free delivery of non-silent finite samples, and shutdown. It reports captured and rendered throughput, CPU, process allocations, engine construction/start managed bytes on the calling thread only (fake sinks pre-created), estimated live managed and RSS change, end-window occupancy range across endpoints, and ring underruns, overruns and drops. Wake-lateness p99 includes startup and is affected by the fake sink's `Thread.Sleep`, OS scheduling, and hardware; it is not processing or acoustic latency. CPU, allocations and RSS incorporate harness/CLR overhead, and a short live-memory delta is not a leak test.

The endpoint matrix is 1, 2, 3, 5, 8, 10, 32, and 64 **synthetic** outputs. The benchmark does not establish device capacity, Bluetooth stability, hardware clocks, real acoustic latency, or Windows WASAPI performance.

## Phase 04 synchronization overhead

Build once and run both modes sequentially from the same checkout. Keep the host quiet and use the same SDK and environment for both:

```bash
DOTNET_TieredCompilation=0 dotnet tools/Sonicast.Core.Benchmarks/bin/Release/net10.0/Sonicast.Core.Benchmarks.dll 3 --phase04=off > /tmp/sync-off.jsonl
DOTNET_TieredCompilation=0 dotnet tools/Sonicast.Core.Benchmarks/bin/Release/net10.0/Sonicast.Core.Benchmarks.dll 3 --phase04=on > /tmp/sync-on.jsonl
DOTNET_TieredCompilation=0 dotnet tools/Sonicast.Core.Benchmarks/bin/Release/net10.0/Sonicast.Core.Benchmarks.dll 30 64 --phase04=on --paced-only > /tmp/sync-sustained.jsonl
```

Without a `--phase04` flag the original nominal-clock scenario remains the default. In the paired Phase 04 runs, compute mode gives both paths the same 1,200 ppm faster source. The off path reads integer frames, while the on path requests a 1.0012 input/output ratio and exercises interpolation, not a unity-rate shortcut. These are CPU/latency microbenchmarks, not a controller or signal-quality benchmark. Paced mode runs the complete Core against independent fake render clocks (deterministic offsets within ±500 ppm) and synthetic coherent clock readings. The report includes end-window correction range; it is distinct from injected absolute device drift. The fake device wake timing is not physical output timing, and these runs do not establish cross-device acoustic synchronization.

Use `--paced-only` when repeating paced trials; it skips the three compute trials per count. Report the mode, time window, sample rate, block size and process CPU definition with results.

## Output limiter cost

```bash
DOTNET_TieredCompilation=0 dotnet tools/Sonicast.Core.Benchmarks/bin/Release/net10.0/Sonicast.Core.Benchmarks.dll --limiter
```

Single-thread compute only, 48 kHz stereo, 480-frame blocks, 2,000 warm-up and 20,000 measured blocks per trial, three trials (median reported in ns per frame). Stages: the former map plus −1 dBFS hard clamp, map plus look-ahead sample-peak limiter on a signal below the ceiling, and the same on a signal about 3 dB above it. Paced engine runs include the limiter in both `--phase04` modes; the compute mode above does not. This is CPU cost, not a signal-quality or true-peak measurement.
