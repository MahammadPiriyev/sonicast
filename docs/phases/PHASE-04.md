# Phase 04 — Audio synchronization and latency compensation

## Baseline and completion gates

Phase 03 is on main at `7b61df8`. The tested Windows baseline recorded 228 Core, 44 deterministic backend/CLI and seven non-audible WASAPI cases (279 total). The maintainer heard the tone and system audio on AirPods + AUX and heard only AUX after the mirror stopped. An audible offset remained; it was not measured. The Phase 03 engine already owned one bounded capture ring, coherent capture-publication timestamps, per-endpoint sinks, and software drift diagnostics. This phase adds opt-in software controls without a driver, OS routing changes, a microphone, a GUI, or another backend.

## Research and choices

- **Clock domains:** one captured frame timeline and one host monotonic reference; each renderer's device clock may have independent rate/skew. A wall clock is for profile dates only. The existing WASAPI `IAudioClock::GetPosition` gives position in units from `GetFrequency` and associated QPC in 100 ns units; integer conversion preserves that pair, rejects overflow and invalid stamps, and never substitutes poll time. `IAudioClock2` exposes a device position, but mixing it with stream-relative frames needs an explicit mapping. [GetPosition](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclock-getposition) · [GetFrequency](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclock-getfrequency) · [DevicePosition](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclock2-getdeviceposition)
- **Estimator:** median of separated sample-pair slopes over a fixed 65-entry window rejects single timestamp/position spikes better than unweighted ordinary least squares. Very short pairs are avoided so jitter is not mistaken for ppm. Implausible deltas, reset and old observations invalidate or restart the estimate; do not publish a stale value beyond 2 s. Nominal sample rate is per clock. Position quantization and transient measurements still affect the estimate.
- **Controller:** capture-relative fill feedback avoids treating render-vs-host ppm as render-vs-capture ppm. A low-pass filter (0.35 s) absorbs short packet jitter; bounded PI trims steady error without a PLL's extra phase/timestamp coupling. Conditional integration avoids windup; applied ratio is limited to ±5000 ppm and slews up to 2000 ppm/s. At a control sample, coherent fresh capture-publication pairs are extrapolated causally by at most 15 ms to reduce bias from staggered render callbacks observing the same capture packet. This is a prediction for the controller only, never authorization to read unpublished audio. Missing or stale data or priming falls back to raw occupancy. The fractional reader ramps between the requested ratios across a block. Like [PipeWire rate matching](https://docs.pipewire.org/1.6/structspa__io__rate__match.html) and [CamillaDSP](https://github.com/HEnquist/camilladsp#readme), the controlled variable is queue fill. A PLL or mapped clock feed-forward could improve a later device model, but would need reliable hardware mapping and handle discontinuities. WASAPI [SetSampleRate](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclockadjustment-setsamplerate) requires shared mode and is not callable on a real-time thread; it is not used for the portable path.
- **Resampling:** four-tap cubic Lagrange fractional interpolation (linear/exact near published edges) costs more than linear but is small, bounded, allocation-free, and has no block/look-ahead buffering beyond existing ring headroom. Windowed-sinc/polyphase gives better near-Nyquist/alias performance but costs coefficients, filter delay and CPU. The ±0.5% path is a small correction, not general format conversion, high-fidelity variable-rate conversion, or pitch preservation. At the maximum ratio, pitch shift is about −8.68/+8.64 cents. In a 48 kHz +3000 ppm analytical sine comparison (996 output samples), absolute RMS error linear → cubic was 0.001108 → 0.00000350 at 1 kHz, 0.06925 → 0.01309 at 8 kHz and 0.31764 → 0.23056 at 18 kHz (unit sine). High-frequency loss/error remains significant. Finite tap handling, the coherent ring read and existing sample-peak clamp remain in effect. [Fractional-delay design](https://ieeexplore.ieee.org/document/482137/)
- **Bluetooth:** [A2DP](https://www.bluetooth.com/wp-content/uploads/Files/Specification/HTML/a2dp_v1-4-1_1752513648/A2DP_v1.4.1/out/en/index-en.html) describes codec/transport/buffer delay, and LE Audio presentation delay is a separate protocol feature. The selected Windows API does not expose an acoustic latency or trustworthy per-device Bluetooth transport/codec value. Do not substitute AirPods model assumptions or codec tables for an actual measurement.

## Engine, delay, and diagnostics

The shared producer ring and independent endpoint render loops remain intact. Legacy reads and routing are unchanged without opt-in. With sync enabled, each endpoint primes a common capture-relative target plus a nonnegative extra offset, with storage reserved by the existing ring. If no explicit profile/offset is provided, use the difference from the largest nominal endpoint buffer as a **software-only** queue-size estimate. Supplying manual offsets replaces this heuristic; measure relative device lag and give the faster endpoint a positive delay. The ceiling is 1000 ms per endpoint and cannot exceed usable ring capacity; reject the individual target with a diagnostic instead of silently growing the ring. The Core control method changes target gradually through the ratio, without rewinding or skipping a healthy running cursor; CLI delay/profile settings apply on the next start. A large live adjustment can take minutes at ±0.5%, and a recovery re-primes instead of concealing damage with unbounded buffering. Stalls and failures remain per endpoint.

| Signal | Evidence |
|---|---|
| Capture position/timestamp | Monotonic host time when captured frames were published; acquisition latency is unknown. |
| Processing | Sampled read/map/write elapsed time; excludes blocking device wait. |
| Ring/queue | Software estimates from ring occupancy and [WASAPI padding](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-getcurrentpadding) divided by nominal sample rate. |
| OS stream latency | Separate backend reading, not added to the queue or represented as acoustic latency. |
| Render position and drift | Backend clock in software-visible stream frames; observe age and estimated ppm; not one-way speaker latency. |
| Converter/transport/device/acoustic delay | Unknown without a controlled physical measurement; profile offsets and uncertainty are user inputs. |

States distinguish initializing, buffering, converging, software-locked, degraded and recovering. The endpoint runtime independently reports stopped/faulted. Software lock means filtered local buffer error within 0.5 ms (or four frames) and a fresh clock estimate for at least 2 s. It is not proof two device timelines agree or the outputs sound together. Reader under/overrun counters reset the controller on discontinuity so a fast reprime does not silently preserve software lock; a backend clock reset independently invalidates lock. No global session rate or endpoint count cap is introduced.

## CLI and calibration

```text
sonicast start --source tone --targets 1 2 --sync --delay 1=120
sonicast calibrate set --profile pair --endpoint 1 --delay-ms 120 --uncertainty-ms 5
sonicast calibrate list --profile pair
sonicast start --source tone --targets 1 2 --sync --profile pair
sonicast calibrate reset --profile pair --endpoint 1
```

The numbers above illustrate syntax, not a device recommendation. Profiles bind a local hash of the endpoint ID to the current mix format/transport, a timestamp, optional uncertainty and added delay. Format/transport mismatch and profile age beyond 30 days require recalibration unless an explicit delay overrides the entry. Relative offsets belong to the tested device set. Reconnects, different peers/default route, invisible codec changes and volume processing can invalidate a matching profile sooner. No automatic microphone is used.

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

The local implementation (`741328e`), CLI/timing (`f9ade1c`) and benchmark harness (`0c94333`) are on `phase-04-audio-sync`. Direct read of the private GitHub remote was unavailable from this VM; the verified Phase 03 baseline was used. No Phase 04 push, merge, hosted CI run, Windows machine changes or Phase 05 work took place.

Acceptance distinguishes simulated queue/position, real software-device observation, and physical acoustic time. Targets are ≤1 ms software/model error and 5–10 ms acoustic error under valid calibration, not promises. Phase 04 Windows runtime, hosted CI, device support, acoustic offset and a physical 60-minute drift test are **PENDING HUMAN / CI**. See [the test procedure](../TESTING.md#phase-04-hardware-validation).
