# Phase 02 — Multi-endpoint audio proof of concept

**Status: COMPLETE FOR THE TESTED WINDOWS CONFIGURATION.**
Plan: [PHASE-02-PLAN.md](PHASE-02-PLAN.md). Decisions: D-026…D-032 in [../DECISIONS.md](../DECISIONS.md).
Sections 1–8 describe the original Phase 02 implementation and automated baseline. Section 9 records the later maintainer-confirmed physical observations. See the [Phase 02B report](PHASE-02B.md) for the current project layout and subsequent verification.

## 1. Environment (verified 2026-12-12)
| Item | Result |
|---|---|
| OS | Windows 11 Pro, build 10.0.26300 |
| Git | Repository root `sonicast/`; `07ad667` and `24bbec1` verified; work branch `phase-02-wip` (D-029) |
| .NET | SDKs 9.0.200, **10.0.405**, 11.0.100; runtimes incl. 10.0.16. `global.json` pins 10.0.405 (`latestPatch`) |
| Packages | NAudio.Core / NAudio.Wasapi 3.3.0 (MIT), xunit.v3 4.0.4 (Apache-2.0). No others |
| Audio endpoints | 32 render endpoints known to Windows; **1 active** at test time (built-in speakers, also the default output). The Bluetooth headphones were not connected |

## 2. Work breakdown
| Step | Owned files |
|---|---|
| Preflight, skeleton, contracts | root files, `*.csproj`, `Audio/`, `Endpoints/` contracts, `Rendering/IRenderSink` |
| Windows audio layer | `Core/Windows/**`, `Capture/*Loopback*.cs`, `tests/**/Hardware/**` |
| Ring, mapper, drift | `Core/Buffers/**`, `Diagnostics/DriftEstimator.cs`, matching tests |
| Tone, routing rules, pipeline, engine, CLI | `Capture/ToneSource.cs`, `Routing/**`, `Rendering/*Pipeline*`, `Engine/**`, `src/Sonicast.Cli/**` |
| Tests, fakes, scalability, hardware checklist | `tests/**/{Fakes,Routing,Capture,Engine,Cli}/**` |
| Independent review + re-review | — |
| Acceptance verification | — |


## 3. Solution structure
```
Sonicast.slnx · global.json · Directory.Build.props (net10.0-windows, nullable, warnings as errors) · Directory.Packages.props
src/Sonicast.Core/   Audio/ Endpoints/ Capture/ Buffers/ Rendering/ Routing/ Diagnostics/ Engine/ Windows/
src/Sonicast.Cli/    Program, ParsedArgs, Commands/{List,Inspect,Start,Diagnose}Command, SingleInstance, LevelMeter
tests/Sonicast.Core.Tests/  Buffers/ Diagnostics/ Routing/ Capture/ Engine/ Cli/ Fakes/ Hardware/
```
Current map of responsibilities: [../ARCHITECTURE.md](../ARCHITECTURE.md#project-boundaries).

## 4. Implementation summary
- **Endpoint discovery:** `WasapiEndpointCatalog` returns ID, name, state, per-role default flags, mix format (rate, channels, mask, representation), form factor, container ID and an optional transport. Transport comes only from the form factor (HDMI/DP) or the parent device enumerator (`USB`, `BTH*`, `HDAUDIO`, `SWD`/`ROOT`); anything else, e.g. `INTELAUDIO` (Intel SST), stays `Unknown` with the evidence shown. Selection uses exact ID, list index or a unique short-ID prefix, never names.
- **Sources (all deliver float32):**
  - `tone`: sine, default 440 Hz at 0.1 (−20 dBFS), hard cap 0.5, 50 ms fade-in, QPC-paced; default duration 10 s.
  - `process`: `ActivateProcessLoopbackAsync(own PID, ExcludeTargetProcessTree)` (R2 asserted), Windows ≥ 10.0.20348 guard, requests float32 48 kHz stereo (accepted as-is on this machine), 5 s activation timeout.
  - `endpoint:<e>`: shared-mode loopback of one endpoint at its mix format; that endpoint can never be a target (R1).
- **Broadcast ring (D-031):** bounded, one writer, unlimited independent readers with priming, underrun and drop-oldest overrun policies and counters; lock-free with a fence-based reservation check; zero allocations on the audio path.
- **Rendering:** one `EndpointPipeline` thread per endpoint (MMCSS "Audio", non-fatal if refused) → `ChannelMapper` (layout, gain, 0 dBFS clamp) → `WasapiRenderSink` (shared mode, event-driven, float32 at the source rate, `AUTOCONVERTPCM | SRC_DEFAULT_QUALITY`). Pre-fill with silence before start; a 2 s device stall, any exception or device invalidation faults only that pipeline.
- **Engine:** initializes the source, then every sink independently, starts the capture, then the pipelines (R8). Partial initialization is allowed; zero usable endpoints → exit 3. Shutdown: stop source → signal all → join against one shared deadline → dispose (a hung client is reported and deliberately not disposed).
- **Feedback prevention (D-032):** R1 enforced before start and at pipeline start (also derived from the source); R3 rejects the native endpoint for `process` unless `--allow-native` (warning: duplicated playback); R4 sibling warning; R5 runtime mute/unmute after default changes (both roles re-read on the control thread; a failed query keeps the current state); R7 single instance; no setting in Windows is ever changed.
- **Diagnostics:** selected/initialized/failed endpoint counts; capture and render formats; frames captured, delivered, read; silence frames; ring occupancy and target; device padding; underruns, overruns, dropped frames; wait timeouts; MMCSS state; `GetStreamLatency` (*Estimated, OS-reported*); drift in ppm from `IAudioClock` vs QPC and source frames vs QPC (*Estimated*). Acoustic latency and acoustic synchronization are **not measured**; no latency compensation in Phase 02.

### Verified API behaviour on this machine (automated, non-audible)
| Question | Observation |
|---|---|
| AUTOCONVERTPCM (render) | Built-in endpoint, mix 48 kHz float stereo: float32 at 44.1 / 48 / 96 kHz all initialize with AUTOCONVERTPCM; without it only 48 kHz is accepted (44.1/96 kHz → `0x88890008 AUDCLNT_E_UNSUPPORTED_FORMAT`). Windows does the rate conversion |
| Process-loopback activation | Succeeds on build 26300; float32 48 kHz stereo accepted on the first attempt |
| Process-loopback silence | Delivers continuous (silent) packets: 144,000 frames in 3.02 s with nothing playing |
| Endpoint-loopback silence | Delivers **no** packets while nothing plays (0 frames in 1 s) — the ring's priming/underrun policy covers this |
| Render buffer release (review C1) | NAudio 3.3.0 lease discards data unless `Release(frames)` is called; regression test proves padding = 480 after writing 480 frames (0 without the fix) |
| `GetStreamLatency` (shared mode) | Reports 0 ms on this endpoint → not informative here |

## 5. CLI
Run before packaging from the repo root: `dotnet run --project src/Sonicast.Cli -c Release -- <command>`.
```
sonicast list [--all] [--json]
sonicast inspect <endpoint> [--json]            (or --endpoint <endpoint>)
sonicast start --source <tone|process|endpoint:<e>> --targets <e> [<e> ...]
               [--duration <s>] [--frequency <hz>] [--amplitude <0..0.5>] [--volume <e>=<0..1>]...
               [--latency-ms <20..1000>] [--stats <s>] [--allow-native]
sonicast diagnose [--json] [--capture-seconds <s>]
```
Exit codes: 0 ok · 1 usage · 2 invalid routing/configuration · 3 no usable endpoint · 4 capture/source failure · 5 another instance running · 10 internal error. Ctrl+C stops gracefully; a second Ctrl+C terminates. Deviations from the plan: D-030.

## 6. Automated verification
| Check | Command | Result |
|---|---|---|
| Restore | `dotnet restore Sonicast.slnx` | up to date |
| Debug build | `dotnet build Sonicast.slnx -c Debug -warnaserror` | 0 warnings, 0 errors |
| Release build | `dotnet build Sonicast.slnx -c Release -warnaserror` | 0 warnings, 0 errors |
| Unit + simulated tests | `dotnet test --solution Sonicast.slnx -c Release --filter-not-trait "Category=Hardware"` | see §6.1 |
| Hardware-trait tests (non-audible) | `dotnet test --solution Sonicast.slnx -c Release --filter-trait "Category=Hardware"` | 7/7 passed |
| CLI | `help`, `list`, `list --all --json`, `inspect 1`, `diagnose`, `diagnose --capture-seconds 3` | exit 0; outputs as in §4 |
| CLI rejections | R1 (`--source endpoint:1 --targets 1`), R3 (`--source process --targets <native>`), duplicate, unknown index, bad amplitude, unknown option, `--frequency nan` | exit 2, 2, 2, 2, 1, 1, 1; "Rejected before any audio started" |

### 6.1 Test results
| Run | Scope | Total | Failed | Notes |
|---|---|---|---|---|
| Final, ×10 sequential | non-hardware | 231 | 0 | 19.8–22.2 s each |
| Final | full suite incl. hardware-trait (non-audible) | 238 | 0 | — |
| Earlier, ×10 sequential | non-hardware | 231 | 1 in run 7 | `HungSink_…` test race (see below) |

Intermittent failures investigated:
- **MD-1** (`Simulated_NFakeSinks…(n: 1)`, timed out once during the re-review): it happened while the reviewer and QA ran builds/tests **concurrently in the same checkout**. The test now prints a full engine snapshot on timeout; it did not recur in 20 sequential runs.
- **`HungSink_IsReportedAfterJoinTimeout…`** failed once: a test race (a write already in flight when the stall began made the "writes unchanged" condition unreachable). Fixed by waiting for the write counter to stop moving; 10/10 clean afterwards.

Coverage: ring (wraparound over 100+ laps, frame alignment, multiple readers, priming, underrun, overrun with exact drop accounting, oversized writes, 1 writer + 8 readers torn-read stress test that fails 3/3 when the overwrite check is disabled), channel mapper (mono/stereo/5.1/7.1, gain, clamp, NaN), drift estimator (±ppm, jitter, bounded memory), routing rules R1/R3/R4/R5, endpoint selection, tone generator, CLI parser, engine failure isolation (init failure, wrong format, mid-stream COM error, stall, all sinks failed, source failures), cancellation/disposal, start/stop ×50 leak check, R1 at pipeline start, per-role native set, adaptive ring target, gain, steady-state allocations.

### 6.2 Simulated scalability (SIMULATED — fake sinks, not device compatibility)
Tone source + N fake sinks (10 ms period), ~0.5 s window after warm-up:

| N | Wall | Threads (before → running) | Working set | Underruns | Overruns | Failures |
|---|---|---|---|---|---|---|
| 1 | 0.61 s | 35 → 37 | 78.7 MB | 0 | 0 | 0 |
| 2 | 0.61 s | 35 → 38 | 79.2 MB | 0 | 0 | 0 |
| 3 | 0.64 s | 35 → 39 | 78.1 MB | 0 | 0 | 0 |
| 5 | 0.64 s | 35 → 41 | 79.2 MB | 0 | 0 | 0 |
| 8 | 0.68 s | 35 → 44 | 79.0 MB | 1 (priming jitter) | 0 | 0 |
| 10 | 0.64 s | 35 → 46 | 79.6 MB | 0 | 0 | 0 |
| 32 | 0.65 s | 35 → 68 | 80.4 MB | 0 | 0 | 0 |
| 64 | 0.65 s | 35 → 100 | 79.0 MB | 0 | 0 | 0 |

One thread per endpoint; memory flat in N; no code-level endpoint limit found (validator 200 targets, parser 500 targets, engine 64 sinks). Steady state with 8 sinks: 794 render cycles in 1 s with 128 bytes allocated process-wide. Start/stop ×50 (3 sinks): threads 20 → 20, handles 400 → 400. CPU per endpoint on real WASAPI devices is **not** predicted by these numbers.

## 7. Independent review
- **First review: REQUEST CHANGES.** C1 (critical): render buffer never released → every endpoint silent while counters looked healthy. H1: missing tests for rules/engine/failure isolation. M1 state races, M2 per-role native rule, M3 R1 only in the CLI, M4 ring target smaller than the device request; L1–L8 and nits.
- **Fixed:** C1 (+ hardware regression test), H1 (QA suite), M1–M4, L1–L3, L5, L6, L8 (engine-level allocation test with fake sinks), nits, QA-01 (NaN frequency), QA-02 (gain validation).
- **Re-review: APPROVE WITH CHANGES.** All critical/high/medium fixes verified, no new races found. Follow-ups: MD-1 (one intermittent scalability-test timeout — diagnosed, see §6.1), L-A (R1 derived from the source — fixed), L-B (failed default query must not unmute — fixed), L-C (activation timeout leftovers — fixed), L-D (see open items).
- **Open (documented, not blocking):**
  - L4 — output clamp is 0 dBFS; the optional −1 dBFS limiter (R9) is deferred.
  - L5 — sources with more than 2 channels are reduced to front L/R (CLI prints a warning).
  - L7 — capture discontinuity flags are not counted; the ring stores no QPC timestamps (Phase 04).
  - L-D — the ring target margin (device buffer + 30 ms) may be too small if a driver delivers very large loopback packets (up to 4096 frames); watch underruns in hardware tests.
  - NAudio's internal allocations on real device paths are not measured (fake-sink measurement only).

## 8. Technical risks X-1…X-5
| ID | Status | Evidence | Verification method | Remaining uncertainty | Next action |
|---|---|---|---|---|---|
| X-1 Process-loopback EXCLUDE scope | **Open** (capture works; scope unknown) | Activation, format and silent-packet delivery verified (non-audible) | HW-CAP-01: audio playing on a non-default endpoint must appear in `diagnose --capture-seconds` | Whether audio sent to non-default endpoints is captured | User runs HW-CAP-01 (optional command in §9) |
| X-2 Intel SST + concurrent Bluetooth streams | **Open** | The built-in endpoint enumerates via `INTELAUDIO` (SST path) | HW-BT-02 / HW-BT-12 with 2 A2DP headphones | Whether a second A2DP sink can stream concurrently | Needs a second Bluetooth headphone (optional) |
| X-3 .NET 10 build | **Closed** | SDK 10.0.405, Debug/Release builds clean with `-warnaserror` | Build | — | — |
| X-4 Loopback vs endpoint volume/mute | **Open** | Not testable without audible playback | HW-CAP-03 | Pre/post-volume behaviour | Optional hardware test; does not block Phase 02 |
| X-5 RATEADJUST behaviour | **Deferred to Phase 04** | AUTOCONVERTPCM verified; RATEADJUST not used in Phase 02 (no drift correction) | E-MD-2 / Q3 | Range, quality, compatibility with AUTOCONVERTPCM | Phase 04 experiment |

Default-endpoint change during playback is handled by muting/unmuting (R5); robust automatic re-routing is not attempted. Endpoint removal/invalidation faults that pipeline only; re-acquisition needs a restart (Phase 06).

## 9. Physical hardware validation

The maintainer confirmed simultaneous Bluetooth and AUX playback, system-audio capture, and duplicate-free mirroring in the tested configuration. An audible latency difference remained. The report includes no acoustic measurements, exact device IDs, or run logs from those listening tests. Multiple concurrent Bluetooth headphones remain unverified. The procedure below describes the planned Phase 02 scenarios. Use the separate [Phase 02B checklist](../TESTING.md#phase-02b-physical-regression) for regression checks after the refactor.

Safety first (HW-SAFE-00): Windows volume ≤ 20 %, AirPods **not in the ears** for the first run (hold them near your ear), short durations. Sonicast never changes Windows volume or default devices. Run in PowerShell from the repo root.

```powershell
# 0. Build once and connect the AirPods Pro (Windows Bluetooth settings), then list endpoints
dotnet build Sonicast.slnx -c Release -warnaserror
dotnet run --project src/Sonicast.Cli -c Release -- list
# Note the '#' index of the AirPods "Headphones" endpoint (A) and of the Realtek "Speakers" endpoint (S).
# Use the "Headphones" endpoint of the AirPods, never the "Hands-Free"/"Headset" one (that one switches to HFP).
```

**HW-POC-01 — two-output test tone (AirPods + Speakers).** Tone mode has no native-endpoint rule.
```powershell
dotnet run --project src/Sonicast.Cli -c Release -- start --source tone --targets A S --duration 10 --stats 2
$LASTEXITCODE    # expect 0
```
Pass: a soft 440 Hz tone is heard on **both** devices; the stats show both endpoints `Running` with `delivered` rising and `underruns` 0 or very low; exit code 0 after 10 s. An audible offset between the devices is expected (Bluetooth latency; synchronization is Phase 04). Optional variants: `--volume A=0.3` (only A quieter); Ctrl+C after 3 s (exits within ~1 s, "Stopped.").

**HW-POC-02 — system audio routed by Sonicast.** Process mode refuses the Windows default output (R3), so choose one setup:
- **(a) three endpoints (preferred):** connect a third output (e.g. the HDMI monitor or USB EarPods), make it the Windows default **yourself** and turn it down; then:
  ```powershell
  dotnet run --project src/Sonicast.Cli -c Release -- start --source process --targets A S --duration 60 --stats 5
  ```
  Play music in a browser at low volume. Pass: the music is heard on A and S (both Sonicast-rendered, the default plays natively); pausing the music silences A and S immediately with no lingering echo (no self-capture); exit 0.
- **(c) two endpoints with explicit duplication:** keep Speakers as the default and run
  ```powershell
  dotnet run --project src/Sonicast.Cli -c Release -- start --source process --targets A S --allow-native --volume S=0 --duration 30 --stats 5
  dotnet run --project src/Sonicast.Cli -c Release -- start --source process --targets A S --allow-native --duration 30 --stats 5
  ```
  The AirPods only receive audio through Sonicast. In the first run S's Sonicast copy is silent (gain 0), so S plays only natively; in the second run S also gets Sonicast's copy, audible as doubling/echo on the speakers. Pass: music on A in both runs, and audible doubling on S only in the second run; `read` rising on both endpoints. Native playback alone is **not** proof that Sonicast rendered to S.

**Negative and optional checks**
```powershell
# R3: process mode to the default output without opt-in → exit 2, no sound
dotnet run --project src/Sonicast.Cli -c Release -- start --source process --targets S --duration 3; $LASTEXITCODE
# R1: an endpoint-loopback source can never be a target → exit 2, no sound
dotnet run --project src/Sonicast.Cli -c Release -- start --source endpoint:S --targets S A --duration 3; $LASTEXITCODE
# HW-CAP-01 (X-1, optional): play audio to a NON-default endpoint (manual, e.g. app output setting), then:
dotnet run --project src/Sonicast.Cli -c Release -- diagnose --capture-seconds 10
# nonZeroSamples > 0 and rmsDbfs > -60 → EXCLUDE capture covers non-default endpoints.
# HW-FN-06 (optional): during HW-POC-01 with --duration 60, switch the AirPods off; only that endpoint becomes Faulted, S continues.
```

The maintainer's report confirms BT + AUX playback. The acoustic offset in the mixed-device procedure and extended configurations such as BT + USB, multiple Bluetooth headphones, multiple AUX/USB, and ≥ 5 mixed endpoints remain pending in the [hardware test matrix](../TESTING.md).

## 10. Acceptance status
| Criterion | Status |
|---|---|
| Restore and build | MET |
| Endpoint enumeration | MET (1 active endpoint on this machine) |
| Dynamic endpoint selection | MET |
| Tone generation | MET (automated); audibility PENDING |
| Bounded broadcast buffer | MET |
| Independent rendering pipelines | MET (simulated); simultaneous Bluetooth and AUX playback confirmed |
| At least one system-capture mechanism | MET (automated); system-audio capture confirmed by maintainer |
| Feedback-prevention rules | MET (unit, engine and CLI) |
| Error isolation | MET (simulated); physical removal PENDING |
| Graceful cancellation | MET (simulated + CLI duration path); Ctrl+C PENDING |
| Automated tests pass | MET (§6.1) |
| No arbitrary endpoint-count limit | MET (review + tests up to 64 sinks) |
| Independent review | MET (APPROVE WITH CHANGES; changes applied) |
| HW-POC-01 | **PENDING** |
| HW-POC-02 | System capture and duplicate-free mirroring confirmed for the tested configuration. The specific procedure variant and quantitative criteria are unrecorded. |

Phase 02 delivered the Windows proof of concept and met the reported mixed-output playback goal. The remaining hardware and synchronization work is tracked in the [roadmap](../ROADMAP.md).
