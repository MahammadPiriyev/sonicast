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
