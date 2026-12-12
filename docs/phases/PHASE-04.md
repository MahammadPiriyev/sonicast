# Phase 04 — Audio synchronization and latency compensation

## Status

| Area | Status |
|---|---|
| Implementation | Complete for the scope below |
| Automated validation | PASS — see [Verification and acceptance](#verification-and-acceptance) |
| Physical audio-to-audio sync | **Partly checked by ear** — Tests A, B and C on wired AUX + Bluetooth earbuds ([session](#physical-session-wired--bluetooth-by-ear)); no acoustic measurement; Tests D, F–H **PENDING (manual)** |
| Physical A/V sync | **PENDING (manual)** — Test E |
| Managed Mode | Driverless workflow documented (D-045); physical check **PENDING (manual)** — Test M |
| Unsupported | Delaying native Mirror Mode playback; delaying video; browser A/V correction; in-app microphone calibration; exclusive mode; true-peak limiting |

No acoustic offset has been measured yet. Every latency figure Sonicast prints is a software figure with an evidence label; none of them is an acoustic measurement, and zero latency is not claimed.

## Baseline and completion gates

Phase 03 is on main at `7b61df8`. The tested Windows baseline recorded 228 Core, 44 deterministic backend/CLI and seven non-audible WASAPI cases (279 total). The maintainer heard the tone and system audio on AirPods + AUX and heard only AUX after the mirror stopped. An audible offset remained; it was not measured. The Phase 03 engine already owned one bounded capture ring, coherent capture-publication timestamps, per-endpoint sinks, and software drift diagnostics. This phase adds opt-in software controls without a driver, OS routing changes, a microphone, a GUI, or another backend.

## Research and choices

- **Clock domains:** one captured frame timeline and one host monotonic reference; each renderer's device clock may have independent rate/skew. A wall clock is for profile dates only. The existing WASAPI `IAudioClock::GetPosition` gives position in units from `GetFrequency` and associated QPC in 100 ns units; integer conversion preserves that pair, rejects overflow and invalid stamps, and never substitutes poll time. `IAudioClock2` exposes a device position, but mixing it with stream-relative frames needs an explicit mapping. [GetPosition](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclock-getposition) · [GetFrequency](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclock-getfrequency) · [DevicePosition](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclock2-getdeviceposition)
- **Estimator:** median of separated sample-pair slopes over a fixed 65-entry window rejects single timestamp/position spikes better than unweighted ordinary least squares. Very short pairs are avoided so jitter is not mistaken for ppm. Implausible deltas, reset and old observations invalidate or restart the estimate; do not publish a stale value beyond 2 s. Nominal sample rate is per clock. Position quantization and transient measurements still affect the estimate.
- **Controller:** capture-relative fill feedback avoids treating render-vs-host ppm as render-vs-capture ppm. A low-pass filter (0.35 s) absorbs short packet jitter; bounded PI trims steady error without a PLL's extra phase/timestamp coupling. Conditional integration avoids windup; applied ratio is limited to ±5000 ppm and slews up to 2000 ppm/s. At a control sample, coherent fresh capture-publication pairs are extrapolated causally by at most 15 ms to reduce bias from staggered render callbacks observing the same capture packet. This is a prediction for the controller only, never authorization to read unpublished audio. Missing or stale data or priming falls back to raw occupancy. The fractional reader ramps between the requested ratios across a block. Like [PipeWire rate matching](https://docs.pipewire.org/1.6/structspa__io__rate__match.html) and [CamillaDSP](https://github.com/HEnquist/camilladsp#readme), the controlled variable is queue fill. A PLL or mapped clock feed-forward could improve a later device model, but would need reliable hardware mapping and handle discontinuities. WASAPI [SetSampleRate](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclockadjustment-setsamplerate) requires shared mode and is not callable on a real-time thread; it is not used for the portable path.
- **Resampling:** four-tap cubic Lagrange fractional interpolation (linear/exact near published edges) costs more than linear but is small, bounded, allocation-free, and has no block/look-ahead buffering beyond existing ring headroom. Windowed-sinc/polyphase gives better near-Nyquist/alias performance but costs coefficients, filter delay and CPU. The ±0.5% path is a small correction, not general format conversion, high-fidelity variable-rate conversion, or pitch preservation. At the maximum ratio, pitch shift is about −8.68/+8.64 cents. In a 48 kHz +3000 ppm analytical sine comparison (996 output samples), absolute RMS error linear → cubic was 0.001108 → 0.00000350 at 1 kHz, 0.06925 → 0.01309 at 8 kHz and 0.31764 → 0.23056 at 18 kHz (unit sine). High-frequency loss/error remains significant. Finite tap handling and the coherent ring read remain in effect; the output passes through the look-ahead limiter and the final clamp (D-041). [Fractional-delay design](https://ieeexplore.ieee.org/document/482137/)
- **Bluetooth:** [A2DP](https://www.bluetooth.com/wp-content/uploads/Files/Specification/HTML/a2dp_v1-4-1_1752513648/A2DP_v1.4.1/out/en/index-en.html) describes codec/transport/buffer delay, and LE Audio presentation delay is a separate protocol feature. The selected Windows API does not expose an acoustic latency or trustworthy per-device Bluetooth transport/codec value. Do not substitute AirPods model assumptions or codec tables for an actual measurement.

## Engine, delay, and diagnostics

The shared producer ring and independent endpoint render loops remain intact. Legacy reads and routing are unchanged without opt-in. With sync enabled, each endpoint primes a common capture-relative target plus a nonnegative extra offset, with storage reserved by the existing ring. Automatic alignment uses each endpoint's known presentation (device buffer + OS-reported stream latency + any stored output latency) and delays the faster endpoints to the slowest; a manual delay adds on top for that endpoint only, and the earliest endpoint gets zero (D-043). The alignment term is capped at 1000 ms. The ring is sized before start for the worst admissible lag with one shared overrun threshold (D-040); an endpoint that cannot fit is rejected and its stream released before start. The Core control method changes target gradually through the ratio, without rewinding or skipping a healthy running cursor; CLI delay/profile settings apply on the next start. A large live adjustment can take minutes at ±0.5%, and a recovery re-primes instead of concealing damage with unbounded buffering. Stalls and failures remain per endpoint.

| Signal | Evidence |
|---|---|
| Capture position/timestamp | Monotonic host time when captured frames were published; acquisition latency is unknown. |
| Processing | Sampled read/map/write elapsed time; excludes blocking device wait. |
| Ring/queue | Software estimates from ring occupancy and [WASAPI padding](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-getcurrentpadding) divided by nominal sample rate. |
| OS stream latency | Separate backend reading, not added to the queue or represented as acoustic latency. |
| Render position and drift | Backend clock in software-visible stream frames; observe age and estimated ppm; not one-way speaker latency. |
| Converter/transport/device/acoustic delay | Unknown without a controlled physical measurement; profile offsets and uncertainty are user inputs. |

States distinguish initializing, buffering, converging, software-locked, degraded and recovering. The endpoint runtime independently reports stopped/faulted. Software lock means filtered local buffer error within 0.5 ms (or four frames) and a fresh clock estimate for at least 2 s. It is not proof two device timelines agree or the outputs sound together. Reader under/overrun counters reset the controller on discontinuity so a fast reprime does not silently preserve software lock; a backend clock reset independently invalidates lock. No global session rate or endpoint count cap is introduced.

## Phase 04 final additions

- **Modes (D-042):** `--sync --mode synchronized|low-latency|video`. Low latency opens the IAudioClient3 shared stream at the smallest safe engine period (multiple of the fundamental, at least 3 ms) only when the mix format is float at the capture rate, and otherwise falls back with the reason in diagnostics. The period applies to the whole endpoint while the stream is open, so other applications on it can be affected.
- **Latency breakdown (D-044):** stats print ring, resampler, limiter, sync-offset, device-buffer, os-stream, transport and acoustic stages with Measured / Estimated / Calibrated / Unobservable labels and the known sum. `video` prints the A/V offset.
- **Application source:** `--source app:<pid|name>` captures one process tree (process loopback INCLUDE, Windows build 20348+). Sonicast and its ancestors are refused (R2), from one Toolhelp snapshot and failing closed.
- **Limiter (D-041):** 1 ms look-ahead sample-peak limiter on every output, about 15–17 ns per stereo frame on the test laptop, allocation-free.
- **Review fixes:** M1 one overrun threshold and worst-case ring sizing; M2 limiter; M3 concurrent adaptive-read stress tests; L1 queue reset keeps the clock tracker; L2 rejected endpoints are released at once; L3 calibration store errors map to usage errors and the lock file cannot go stale; L4 manual delay no longer disables automatic alignment; S1 `GetPosition` S_FALSE returns no sample (verified in NAudio); S2 bursty callbacks no longer prevent lock (mean-request compensation).
- **Final review fixes:** H1 limiter sliding-minimum overflow on long rising-gain runs (could throw on the audio thread); M-1 estimated output latency was labelled calibrated; L-1 ancestor walk failed open.
- **Known limitations (low):** the rejection loop removes the endpoint needing the most extra delay first, which in unusual mixes may not be the cause (L-2); a lasting change in render request size biases the queue for up to ~4096 callbacks (L-3); the endpoint that set the start-time normalisation cannot lower its own runtime trim (L-4); `diagnose` briefly initializes a minimum-period stream on each endpoint (never started) (L-5). In the virtual model, endpoints with different render callback periods are offset by the period difference, and a source jump just below some readers' overrun threshold recovers slowly on those readers ([benchmarks](PHASE-04-BENCHMARKS.md#phase-04-final--virtual-scenario-matrix)).

## CLI and calibration

```text
sonicast start --source tone --targets 1 2 --sync --delay 1=120
sonicast calibrate set --profile pair --endpoint 1 --delay-ms 120 --uncertainty-ms 5
sonicast calibrate list --profile pair
sonicast start --source tone --targets 1 2 --sync --profile pair
sonicast calibrate reset --profile pair --endpoint 1
```

The numbers above illustrate syntax, not a device recommendation. Profiles bind a local hash of the endpoint ID to the current mix format/transport, a timestamp, optional uncertainty and added delay. Format/transport mismatch and profile age beyond 30 days require recalibration unless an explicit delay overrides the entry. A profile can also hold an absolute output latency beyond the OS stream (`--output-latency-ms`, kind `measured` or `estimated`); it feeds automatic alignment and the A/V offset. See the [calibration guide](../CALIBRATION.md). Relative offsets belong to the tested device set. Reconnects, different peers/default route, invisible codec changes and volume processing can invalidate a matching profile sooner. No automatic microphone is used.

## Mirror Mode and Managed Mode feasibility

In process Mirror Mode, the native Windows output still plays outside Sonicast. It cannot be delayed by this code. If AUX is native and AirPods are the only managed output, sync can stabilize that one managed queue, but cannot solve the native-vs-managed acoustic skew. R1, process-tree self-exclusion, native-route suppression, explicit native opt-in warning and the capture start gate are unchanged. Sonicast-generated tone is fully managed; an already-isolated capture source is another test candidate.

| Platform or design | Feasible path and gate |
|---|---|
| Windows | Loopback copies while native playback continues ([Microsoft](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording)). For existing audio, prototype against a separate existing, deliberately inaudible source endpoint (not any render target) or a future signed virtual endpoint. [SysVAD](https://learn.microsoft.com/en-us/samples/microsoft/windows-driver-samples/sysvad-virtual-audio-device-driver-sample/) is a driver sample, not a production installed product. Driver signing, installation, security boundary, updates and distribution need separate approval. |
| Linux | A PipeWire graph with a virtual sink/explicit stream routes can isolate a source; actual permissions and [WirePlumber policy](https://pipewire.pages.freedesktop.org/wireplumber/policies/linking.html) matter. Do not ship a backend or change a graph in this phase. |
| macOS | [Core Audio taps](https://developer.apple.com/documentation/CoreAudio/capturing-system-audio-with-core-audio-taps) and [aggregate devices](https://developer.apple.com/documentation/coreaudio/audiohardwareaggregatedevice) are candidates. Recording authorization, OS availability, muting/isolation and cleanup need physical testing. |
| All | For later opt-in Managed Mode: prove that originals are inaudible and the graph cannot loop before opening any render stream; record the exact routes actually acquired; restore only owned/unchanged routes; detect stale state after crash; never take a system default over silently. No implementation of these system-routing changes is included. |

## Verification and acceptance

See [Phase 04 benchmarks](PHASE-04-BENCHMARKS.md) for the complete virtual matrix, production-ring packet model, and paired wall-time measurements. Independent review found a real packet-phase alias risk behind apparently stable per-reader fill. Bounded capture-phase extrapolation and a staggered-packet integration model were added, plus per-read recovery detection and suppression of active lock in stopped/faulted/muted pipelines. Re-review found no open Critical or High defects within the documented software queue-control scope. Per-device runtime presentation-time correlation and actual acoustic verification remain open.

On Debian 13 x64 with .NET 10.0.405, full solution Debug and Release builds (including Windows-targeted code) passed with zero warnings/errors. The Linux Core run passed **263/263** (35 added over the 228-case baseline); the deterministic, Windows-targeted assembly passed **61/61 on Linux** with the hardware trait excluded (17 added over 44). The latter is managed-code verification, not Windows/COM runtime validation. No hardware tests were removed. The seven non-audible Windows WASAPI cases were not run in this phase. CLI help smoke passed.

```bash
dotnet restore Sonicast.slnx --disable-parallel -m:1
dotnet build Sonicast.slnx -c Release --no-restore -warnaserror -m:1 -p:UseSharedCompilation=false
dotnet build Sonicast.slnx -c Debug --no-restore -warnaserror -m:1 -p:UseSharedCompilation=false
dotnet tests/Sonicast.Core.Tests/bin/Release/net10.0/Sonicast.Core.Tests.dll
dotnet tests/Sonicast.Audio.Windows.Tests/bin/Release/net10.0-windows/Sonicast.Audio.Windows.Tests.dll -trait- 'Category=Hardware'
```

The implementation (`741328e`), CLI/timing (`f9ade1c`) and benchmark harness (`0c94333`) are on the Phase 04 branch, built on the verified Phase 03 baseline. No Phase 04 push, merge, hosted CI run, Windows machine changes or Phase 05 work took place.

### Phase 04 final verification (Windows)

Windows 11 Pro (build 26300), .NET 10.0.405, on the branch `phase-04-windows` (not merged or pushed):

| Check | Result |
|---|---|
| Debug and Release builds with `-warnaserror` | PASS, 0 warnings |
| `dotnet test --solution Sonicast.slnx -c Release --no-build --filter-not-trait "Category=Hardware"`, three runs | PASS 455/455 each (about 50–61 s) |
| Hardware trait (non-audible WASAPI, Initialize only) | PASS 10/10 |
| Concurrent adaptive-read stress (M3), scenario matrix 2–64, 65-minute virtual run, 8-endpoint allocation check | PASS (simulated) |
| CLI smoke without sound: `diagnose` engine periods, `calibrate set/list/reset` with output latency, `--mode` and `--source app:` validation and refusals | PASS |
| Engine period probe on the two built-in Realtek endpoints | 10 ms default = fundamental = min = max; low-latency path not available below 10 ms on this hardware |
| Independent technical review | REQUEST CHANGES (H1 limiter crash, M-1 evidence label) → fixed with regression tests; lows L-1 fixed, L-2…L-5 documented |

No sound was played, no microphone was used, and no Windows setting was changed during this verification.

### Software lock on real devices (follow-up)

The first audible session showed that, on the test tone, the controller never reached software lock in 30 s and its correction swung by about ±900 ppm while both device clocks were within about ±10 ppm of the host clock. Measured on this machine:

| Signal | Measured |
|---|---|
| `Thread.Sleep(2)` wake interval (former tone producer) | p50 15.1 ms, max 26.7 ms: 720-frame bursts |
| Process loopback packets | 480 frames every 10.0 ms (p99 11.2 ms) |
| Render requests (wired, Bluetooth) | 480 frames every 10.0 ms (p95 ≤ 0.44 ms late) |
| Tone producer, worst single stall | 28 ms |
| Process loopback while nothing plays | timeline wanders by up to ±15 ms (not tied to a device clock); clean when audio plays |

Cause: the controller read the raw capture staircase at the render thread's wake time, so producer bursts, late packets and render wake jitter all reached it as queue error. Fix (D-047): a second-order delay-locked loop filters the capture publications and the render requests, and the controller reads the filtered capture position at the de-jittered request time. The test tone now writes fixed 10 ms blocks with a high-resolution waitable timer. Lock thresholds were not changed.

| On the same two devices | Before | After |
|---|---|---|
| Software lock, test tone | not reached in 30 s | about 15 s, held |
| Steady correction | ±900 ppm | mostly within ±40 ppm (max about 80) |
| Filtered queue error | up to 160 frames (3.3 ms) | within ±4 frames |
| Real application audio (process loopback) | locked, ±190 ppm | locked about 15 s, −39…+54 ppm |
| Under/overruns during playback | 0 | 0 (one underrun at the start of the application test, when the player started) |

Filter residuals against a least-squares reference: render requests p95 4.8–7.9 frames (raw 26–33), process loopback with audio p95 3.0 frames, tone after the fix p95 6.8 frames. Two Low review findings remain documented: the error bound is symmetric while wake jitter is one-sided, which can leave a sub-millisecond, load-dependent offset between endpoints that calibration absorbs; and the controller test models the pipeline loop instead of running it.

### Physical session (wired + Bluetooth, by ear)

One wired AUX headset and one pair of Bluetooth earbuds (A2DP), built-in audio, Windows 11. Low level (`--amplitude 0.03`). The maintainer listened; nothing was recorded or measured acoustically.

| Test | Command (abridged) | Observation | Software |
|---|---|---|---|
| A baseline | `--source tone` (no sync), 10 s | both outputs played; wired started first (Bluetooth stream opens about 0.4 s later); offset not noticed on a continuous tone | 0 under/overruns |
| B automatic | `--source tone --beep --sync`, 30 s | beeps heard from both outputs, no echo, no clicks | locked about 20 s, ±50 ppm, 0 under/overruns; automatic offset 0 ms because Windows reports 0 ms stream latency for both outputs |
| C manual | `--beep --sync --delay <wired>=200`, then `=150` | both sounded better than without delay, with no audible offset between the earpieces; 150 ms and 200 ms were not distinguished | 0 under/overruns |

Result: the Bluetooth output trails the wired one by roughly 150–200 ms beyond what Windows reports. This is an **Estimated** value by ear, not a measurement; the phone method in TESTING gives a Measured value. Automatic alignment cannot see this delay without a stored output latency (calibration), because the Bluetooth stack reports none.

Acceptance distinguishes simulated queue/position, real software-device observation, and physical acoustic time. Targets are ≤1 ms software/model error and 5–10 ms acoustic error under valid calibration, not promises. Phase 04 Windows runtime, hosted CI, device support, acoustic offset and a physical 60-minute drift test are **PENDING (manual) / CI**. See [the test procedure](../TESTING.md#phase-04-hardware-validation).
