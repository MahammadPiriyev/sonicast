# Phase 03 — Production Core Audio Engine

## Goal, baseline and scope

Harden the existing single-capture, bounded broadcast ring and independent render pipelines. Baseline: `eeba78c` (Phase 02B). Its report records 199 portable, 44 deterministic Windows and seven device-dependent WASAPI tests on Windows. The owner confirmed Bluetooth + AUX playback, system capture and duplicate-free mirroring on that baseline. On the cloud baseline, 199 portable tests also ran. This phase leaves Phase 04 synchronization, Managed Mode, hot-plug recovery, Avalonia, Linux/macOS audio backends and drivers out of scope.

## Engineering audit and review

| Severity | Finding | Treatment |
|---|---|---|
| Critical | No Critical issue identified in code review. | No claim of proof across all devices or drivers. |
| High | An endpoint Stop exception could escape its render thread, and one teardown exception could skip releasing other resources. | Contain worker and control-side cleanup faults. Keep shutdown thread ownership; separate cleanup messages from the primary fault. |
| High | Start rollback missed some invalid-format/allocation errors and partially started producers; duplicate Start could reinitialize a session. | Validate canonical format and size inside rollback, close incomplete ownership and refuse duplicate Start. Sessions are one-shot; create a fresh engine to restart. |
| High | Independent review found that CLI final stats were captured before shutdown, hiding cleanup faults. | Snapshot after shutdown; retain source diagnostics even if Dispose invalidates getters. |
| Medium | Non-finite samples could send full-scale impulses or contaminate the other channel in a stereo mix. Stereo float accumulation could overflow before gain. | Silence malformed inputs individually, widen stereo arithmetic before applying gain and enforce a sample-domain ceiling. |
| Medium | Signaled requests with no writable frames could spin and never reach the old consecutive-timeout watchdog. Cancellation could send another block after the wait was released. | Apply a monotonic no-progress deadline and back off only on spurious signals. Check cancellation before opening the stream and after waits. |
| Medium | Matching-layout outputs each allocated a separate read scratch buffer without needing it. | Map in place for exact matching channel counts. Keep scratch separate for remapped layouts; preserve single-writer ring publication and overrun fencing. |
| Medium | A capture startup exception could leave an unstarted Thread in the Windows capture loop; a timed-out capture could be joined again in Dispose. | Only publish a launched thread, report timeout, and check cancellation during packet draining. Never release resources still used by a stalled native thread. Windows runtime verification is still pending. |
| Low | Poll-based capture and render clock estimates were not equivalent to measured acoustic latency; diagnostics lacked comparable software observations. | Publish ring position and monotonic host time; retain backend render position, sampled read/map/write duration and process metrics. No acoustic claim. |

The reviewer examined lifecycle, cancellation, timing publication, mapping, memory, routing and portable boundaries; the High visibility finding and empty-signal finding were addressed. Current test coverage includes finite mapping, in-place equivalence, preserving source diagnostics after disposal, malformed format/partial initialization, stop-fault isolation, post-wait cancellation, timing and prior ring/concurrency/allocation/scaling tests.

## Audio contract and choices

Core consumes interleaved float32 PCM. Existing mono, stereo, routing, muting and endpoint rules remain. The output path clamps at approximately 0.8912509 (−1 dBFS sample peak) after per-endpoint gain (0–1); samples below the threshold are not normalized. Non-finite samples become silence before mixing. This is an instantaneous sample safety ceiling, not a loudness normalizer, compressor or true-peak limiter. It has no look-ahead or extra buffering and can audibly distort sustained overload. Overshoot between samples, or after endpoint conversion, is not guaranteed to stay below the ceiling. True-peak measurement requires reconstruction/oversampling; see [ITU-R BS.1770-5, Annex 2](https://www.itu.int/rec/R-REC-BS.1770-5-202311-I).

| Resampling option | Quality, work and decision |
|---|---|
| Existing backend conversion | WASAPI supplies sample-rate conversion when needed via [AUTOCONVERTPCM and SRC_DEFAULT_QUALITY](https://learn.microsoft.com/en-us/windows/win32/coreaudio/audclnt-streamflags-xxx-constants). It keeps Core independent and avoids double conversion, a new dependency or hand-tuned filters. Real device quality/CPU were not measured here. |
| Portable linear interpolation | Small state and cheap arithmetic, but inadequate anti-alias rejection for general downsampling. Rejected as a default. |
| Windowed-sinc/polyphase FIR | Suitable for bandlimited conversion with explicit stopband/latency trade-offs, at the cost of filter design, coefficient/state memory, per-output work and group delay. Revisit only when a backend needs it. |
| Adaptive ratio/delay | Would require a drift controller, discontinuity policy and acoustic validation. Deferred to Phase 04. |

## Diagnostics and synchronization preparation

The ring publishes an exclusive capture frame position plus host Stopwatch ticks, coherent while no write changes the observation. This is the time the software published a block, not when hardware acquired it. Endpoint timing samples retain backend position and host time, independently of the estimated drift. Buffer occupancy, padding, reads, delivered frames, drop/under/overruns, wait timeouts and endpoint failures remain visible. Processing duration samples the read/map/write path, excluding waits, at the configured timing interval. CPU time and memory are process-wide observations sampled on the control thread, not audio-thread attribution; managed memory is approximate. Session elapsed time is monotonic and frozen on stop. No synchronization correction or acoustic calibration was implemented.

## Verification and exit gate

Cloud verification: Debian 13 x64, 9 exposed CPU threads, 9.7 GiB RAM, 20 GB volume, .NET SDK 10.0.405 / runtime 10.0.16. Final restore and full solution Debug/Release builds passed with **zero errors and warnings**, including the Windows-targeted projects at compile time only. All **228 portable cases** passed (0 failed/skipped/not run), up from 199 on the baseline. None of the baseline tests were removed or weakened. The 44 deterministic Windows cases and seven device-dependent cases were not rerun.

```bash
dotnet restore Sonicast.slnx --disable-parallel -m:1
dotnet build Sonicast.slnx -c Release --no-restore -warnaserror -m:1 -p:UseSharedCompilation=false
dotnet build Sonicast.slnx -c Debug --no-restore -warnaserror -m:1 -p:UseSharedCompilation=false
dotnet tests/Sonicast.Core.Tests/bin/Release/net10.0/Sonicast.Core.Tests.dll
```

See the [measured benchmark](PHASE-03-BENCHMARKS.md) for all eight counts, short paired comparisons and the 30 s synthetic run. At 64 outputs, the compute median moved from 162.20 to 184.98 million aggregate endpoint frames/s, with zero managed bytes on the measured thread and higher p99 batch time. The paced calling-thread startup allocation fell by 241,568 B; short paced CPU moved in both directions across the matrix. The candidate completed the 30 s synthetic run with no underruns, overruns, drops or faults. These are not hardware measurements.

The local implementation (`d456e49`) and harness (`6d82740`) are on `phase-03-production-core`. GitHub read/write access is not configured in this workspace. The cloud verification and independent re-review found no outstanding Critical or High findings; Phase 03's release gate remains open pending Windows/CI and the maintainer's hardware smoke.

- **PENDING Windows runtime and hosted CI for Phase 03.** The workflow builds/tests Core on Windows, Ubuntu and macOS, and builds the solution plus runs non-hardware Windows backend/CLI tests on Windows. No push, CI trigger or remote merge was made. Existing Phase 02B CI results are not evidence for Phase 03.
- **PENDING HUMAN.** Run the [Phase 03 Windows smoke tests](../TESTING.md#phase-03-windows-smoke-test), including low-level AirPods + AUX tone, system capture and native-output exclusion. Record regressions, not device IDs. Wider hardware capacity and acoustic synchronization are not claimed.
- Native calls can hang past the deadline. The engine reports and leaves the live native client alone rather than forcing release and risking a crash. There is no automated proof of indefinite runtime, real device scheduling, Windows default-route transitions or driver behavior in this cloud. Keep the earlier physical checks separate and obtain approval before Phase 04.
