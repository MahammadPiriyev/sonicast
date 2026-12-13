# Sonicast Testing Strategy

## Principles
1. **Never claim a test passed without executing it.** Record the exact command and the result.
2. **Separate automated verification from hardware verification.** Every report has two sections:
   - *Automated verification:* builds, unit and integration tests, analyzers. Run locally or in CI.
   - *Hardware verification:* performed manually on physical devices. Results stay `PENDING` until confirmed.
3. **Label measured vs estimated values.**
   - `Measured`: acoustic measurement, with method, tool and sample count.
   - `Estimated (OS-reported)`: derived from APIs, for example `GetStreamLatency` or `GetPosition`.
   - `User-calibrated`: an offset the user set manually.
4. **Simulated results are not physical results.** Fake or null render sinks never prove Bluetooth, USB or driver capacity.

## Test levels
| Level | Scope | Tooling | Runs where |
|---|---|---|---|
| Unit | Broadcast ring, channel mapping, routing/feedback rules (R1–R5, R8), endpoint model | xUnit v3 | Local + CI |
| Integration | Engine with fake capture and fake sinks, N = 1…64 (no MMCSS registration) | xUnit v3 | Local + CI |
| Windows unit and integration | CLI parsing and endpoint resolution, backend policy and format helpers | xUnit v3 | Windows local + CI |
| Desktop unit and integration | ViewModel, settings, engine ownership, gain, metering and endpoint volume sync with in-memory outputs and fake volume controls | xUnit v3 | Windows local + CI |
| Device | WASAPI enumeration, loopback capture and render setup without starting playback | Windows xUnit `[Trait("Category","Hardware")]` | Windows local |
| Manual hardware | Audibility, sync, BT/USB/AUX behaviour, hot-plug, sleep/resume | Matrix below | Manual |
| Soak / scalability | Long runs; CPU and memory per endpoint count | `dotnet-counters`, ETW/WPA, PoC `--stats` | Local |

## Standard verification commands

The test projects use xUnit v3 on Microsoft.Testing.Platform (D-027). On Windows run:

```powershell
dotnet --version
dotnet restore Sonicast.slnx
dotnet build Sonicast.slnx -c Debug --no-restore -warnaserror
dotnet build Sonicast.slnx -c Release --no-restore -warnaserror
dotnet test --project tests/Sonicast.Core.Tests/Sonicast.Core.Tests.csproj -c Release --no-build
dotnet test --project tests/Sonicast.Audio.Windows.Tests/Sonicast.Audio.Windows.Tests.csproj -c Release --no-build --filter-not-trait "Category=Hardware"
dotnet test --project tests/Sonicast.Desktop.Tests/Sonicast.Desktop.Tests.csproj -c Release --no-build
dotnet test --project tests/Sonicast.Audio.Windows.Tests/Sonicast.Audio.Windows.Tests.csproj -c Release --no-build --filter-trait "Category=Hardware"
```

For the portable suite on Windows, Linux or macOS:

```text
dotnet restore tests/Sonicast.Core.Tests/Sonicast.Core.Tests.csproj
dotnet build tests/Sonicast.Core.Tests/Sonicast.Core.Tests.csproj -c Release --no-restore -warnaserror
dotnet test --project tests/Sonicast.Core.Tests/Sonicast.Core.Tests.csproj -c Release --no-build
```

The [CI workflow](../.github/workflows/ci.yml) runs the portable commands on Windows, Ubuntu and macOS. The Windows job builds the solution and runs the desktop and Windows backend/CLI tests with the hardware trait excluded. The 11 hardware-trait cases need a suitable Windows machine. They enumerate endpoints, start loopback capture briefly, initialize render sessions and write silence into an unstarted buffer. They start no render stream and store no audio.

## Phase 02B physical regression

The maintainer confirmed simultaneous Bluetooth and AUX playback, system-audio capture, and duplicate-free mirroring on the refactored build. Acoustic synchronization measurements and simultaneous playback to multiple Bluetooth devices remain **PENDING**. The commands below reproduce the playback checks and the non-audible R1 routing rejection.

The Phase 02B closeout verified the R1 CLI rejection with exit code 2 while the session mutex was held to prevent playback. [Routing verification](phases/PHASE-02B.md#ci-and-physical-checks)

Run from the repo root in PowerShell after building Release. Follow HW-SAFE-00 below. Keep both devices at low volume, keep headphones out of your ears during the first run, and stop on unexpected sound. Connect one Bluetooth stereo endpoint and one independently addressable AUX output. Use the CLI list to enter their current indices locally. Avoid the Bluetooth hands-free endpoint.

```powershell
dotnet run --project src/Sonicast.Cli -c Release --no-build -- list
$bt = Read-Host 'Bluetooth stereo endpoint index'
$aux = Read-Host 'AUX endpoint index'
```

| Check | Setup and expected result |
|---|---|
| Two-device test tone | Both outputs play the low-level tone. Both target pipelines report delivery. The audible offset may remain. |
| Bluetooth and AUX system-audio mirroring | Use a third endpoint already configured as the native output, with both Bluetooth and AUX as non-default targets. Play a low-volume clip on the native route and pause it during the run. Both target pipelines deliver audio and stop producing audible content when the clip pauses. |
| Duplicate-free playback | In a setup with AUX already configured as the native output and Bluetooth as the non-default target, play a low-volume clip. AUX keeps one native copy and Bluetooth plays the Sonicast copy. Only Bluetooth appears as a Sonicast target. |
| Unsafe endpoint-loopback rejection | Stop the source clip first. The command must exit 2 with an R1 error before opening a render stream. |

```powershell
# Two-device test tone
dotnet run --project src/Sonicast.Cli -c Release --no-build -- start --source tone --targets $bt $aux --amplitude 0.05 --duration 10 --stats 2

# System-audio mirroring with a separate native endpoint
dotnet run --project src/Sonicast.Cli -c Release --no-build -- start --source process --targets $bt $aux --duration 30 --stats 2

# Duplicate-free playback with AUX as the native endpoint
dotnet run --project src/Sonicast.Cli -c Release --no-build -- start --source process --targets $bt --duration 30 --stats 2

# Unsafe endpoint-loopback rejection
dotnet run --project src/Sonicast.Cli -c Release --no-build -- start --source "endpoint:${aux}" --targets $aux $bt --duration 3
$LASTEXITCODE
```

After any device or default change, run `list` again and re-enter the indices. If a required native-route setup is unavailable, leave that check pending.

## Automated scalability (simulated)
| ID | Scenario | Expected | Status |
|---|---|---|---|
| SIM-01 | 1, 2, 3, 5, 8, 10 fake sinks | All pipelines run, every sink receives audio, no faults | **PASS (simulated, Phase 02)** — see PHASE-02.md |
| SIM-02 | 32, 64 fake sinks | Same; one thread per sink; flat memory | **PASS (simulated, Phase 02)**; no software knee within 64. Fake sinks do not predict WASAPI/driver/radio cost |

---

# Hardware test matrix

The maintainer confirmed simultaneous Bluetooth and AUX playback, system-audio capture, and duplicate-free mirroring in Phase 02 and again on the Phase 02B build. Acoustic synchronization measurements, row-specific quantitative criteria, and multi-Bluetooth cases below remain `PENDING` where their results were not recorded. [Phase 02 observations](phases/PHASE-02.md#9-physical-hardware-validation) · [Phase 02B verification](phases/PHASE-02B.md#ci-and-physical-checks)

- CLI syntax as implemented in Phase 02 (D-030): `start --source <tone|process|endpoint:<e>> --targets <e> [<e> ...]`; targets may be space- or comma-separated. Run from the repo root as `dotnet run --project src/Sonicast.Cli -c Release -- <command>` (shown below as `sonicast <command>`).
- **Phase** column: `PoC` = required or possible in Phase 02; `03+`, `04`, `06`, `09` = later phases; `Info` = documentation only, with no pass/fail.

## Safety and data rules (apply to every row)
- Hardware tests are executed manually.
- Any step that changes drivers, the registry, Windows services or Windows audio/Bluetooth settings is **manual and opt-in**. Record what you changed and revert it afterwards.
- Never record the following in committed files: Bluetooth MAC addresses, serial numbers, endpoint IDs, container GUIDs, the machine name or personal device names. Redact logs and screenshots before committing.
- Volume:
  - start at **10–20 %** on every device and raise it gradually;
  - wear **no in-ear devices** during HW-FN-08 or any feedback experiment;
  - never leave devices unattended at volume during soak tests.

| ID | Scenario | Prerequisites / hardware | Steps | Expected | Metrics | Pass / fail | Phase | Status |
|---|---|---|---|---|---|---|---|---|
| HW-SAFE-00 | Safety gate before any session | System volume control | Set system and device volume to ≤ 20 %; confirm output on a speaker or on headphones held away from the ears | All tests start at low volume | Start volume per device | Each log records the start volume; abort on any sudden loud sound | PoC | PENDING |

### Common procedure (referenced as **P**)
1. Run HW-SAFE-00.
2. Connect or pair the listed hardware and confirm that each device appears in Windows Sound settings.
3. **Native endpoint (D-010):** set the Windows default output to an endpoint that is **not** a target. Otherwise pass `--allow-native` and note the expected doubling.
4. `sonicast list` → note the indices locally; do not commit IDs.
5. `sonicast start --source process --targets <i1> <i2> … --stats 5`. Do not run `diagnose` while `start` is active (it is refused, exit 5).
6. Play the reference signal:
   - (a) a music clip;
   - (b) a 1 kHz sine, used to check pitch with a phone tuner app;
   - (c) a 1 Hz click track, used for sync.
7. Listen on every target for 5 min. Stop with `Ctrl+C`; the process must exit within 5 s.

### Metrics (referenced as **M**)
- Per endpoint: state, mix format, frames written, underruns, overruns (drop-oldest), padding (ms), OS-reported stream latency (*estimated*), drift (ppm, *estimated*, after ≥ 60 s).
- Per process: CPU %, working set, thread count, handle count.

### Generic pass criteria (referenced as **G**; provisional thresholds, revise after the Phase 02 baseline)
- Audible on every target for 5 min, with no audible dropout.
- **≤ 1 underrun per endpoint per 5 min.**
- No feedback or echo build-up.
- Clean exit within 5 s.
- Handle count within ±5 % of the pre-start baseline after stopping.

## Proof of concept acceptance and capture
| ID | Scenario | Prerequisites / hardware | Steps | Expected | Metrics | Pass / fail | Phase | Status |
|---|---|---|---|---|---|---|---|---|
| HW-POC-01 | Fan-out with internal test source | Any 2 render endpoints | `start --source tone --targets i1 i2 --duration 10 --stats 2` (exact commands in PHASE-02.md) | Tone or click heard on both | M | G on both endpoints | PoC (acceptance) | PENDING |
| HW-POC-02 | System capture to ≥ 2 Sonicast targets | Setup (a) 3 endpoints with default = non-target, or (c) `--allow-native` | P with `--source process` | Music heard on both targets (plus native doubling in (c)) | M | G; in setup (a) the non-target default endpoint has no echo | PoC (acceptance) | System capture and duplicate-free mirroring confirmed in tested setup; exact procedure variant and metrics unrecorded |
| HW-CAP-01 | E-CAP-1: EXCLUDE scope on a non-default endpoint | 2 endpoints X, Y; tone-generator app | Default = Y; play a tone from the app to X; run the `diagnose` capture-scope probe with EXCLUDE(self); repeat with INCLUDE(tone-app PID) | Tone present in EXCLUDE capture → scope covers all endpoints | RMS per mode | Tone RMS > −60 dBFS confirms all-endpoint scope. Otherwise record the X-1 finding and switch to the endpoint-loopback fallback | PoC | PENDING |
| HW-CAP-02 | E-CAP-7 / E-FB-1: own-render exclusion | Endpoint A + default endpoint | Sonicast renders a tone to A, captures with EXCLUDE(self); repeat on the default endpoint | Sonicast's tone absent from the capture | RMS | RMS ≤ −80 dBFS | PoC | PENDING |
| HW-CAP-03 | E-CAP-5: capture vs endpoint volume/mute (X-4) | Any endpoint | Tone playing; endpoint volume 100 % → 10 % → mute | Record behaviour | RMS per step | Info: record whether RMS changes (> 1 dB) | PoC | PENDING |
| HW-CAP-04 | E-CAP-2: silence handling | Idle system | Capture 60 s of silence, then play | No stall; outputs resume immediately; no noise emitted | Packet interval, gaps | No pipeline stuck; no gap > 100 ms after audio resumes | PoC | PENDING |
| HW-CAP-05 | E-CAP-6: protected (DRM) content | Browser playing DRM-protected video | `start` while the video plays | Record: silence or audio | RMS | Info | PoC | PENDING |
| HW-CAP-06 | Exclusive-mode app on a target | App that uses WASAPI exclusive mode | Start the exclusive app on a target endpoint during `start` | That pipeline is `Faulted` with a reason; others continue; no crash | HRESULT, state | Clean error, no hang, others uninterrupted | PoC | PENDING |
| HW-CAP-07 | E-CAP-4: late child process of Sonicast | PoC test hook | Spawn a child process that plays a tone | Child audio excluded | RMS | RMS ≤ −80 dBFS | 03+ | PENDING |

## Bluetooth
| ID | Scenario | Prerequisites / hardware | Steps | Expected | Metrics | Pass / fail | Phase | Status |
|---|---|---|---|---|---|---|---|---|
| HW-BT-01 | 1 BT endpoint | 1 A2DP headphone | P | Audio on the headphone | M | G | PoC | PENDING |
| HW-BT-02 | 2 BT endpoints (E1) | 2 A2DP headphones, one radio | P | Both play. If Windows refuses the 2nd stream, record a capacity finding (not a Sonicast defect) | M, BT stutter notes | G, or capacity finding documented with the error | PoC | PENDING |
| HW-BT-03 | 3 BT endpoints (E2) | 3 A2DP headphones | P | As BT-02 | M | G or capacity finding | PoC | PENDING |
| HW-BT-04 | 4 BT endpoints (E2) | 4 A2DP headphones | P | As BT-02 | M | G or capacity finding | PoC | PENDING |
| HW-BT-05 | 5 BT endpoints, extended target (E2) | 5 A2DP headphones | P, adding one headphone at a time | Knee point N found | Underruns per endpoint per 10 min | Report max N where every endpoint has ≤ 1 underrun per 10 min | PoC | PENDING |
| HW-BT-06 | BT headphones + BT speaker | ≥ 1 headphone, ≥ 1 BT speaker | P | All play | M | G | PoC | PENDING |
| HW-BT-07 | Profile change, triggered by user | Headset with mic, + 1 other target | P; switch the headset to its hands-free endpoint in Sound settings (manual) | That pipeline changes state and is reported; other target continues | Lifecycle log | Other endpoints have no gap > 1 s | PoC | PENDING |
| HW-BT-08 | BT disconnect | ≥ 2 targets including 1 BT | P; power off the headset mid-playback | BT pipeline `Faulted` (reason logged); others continue | M | No gap > 1 s on the others | PoC | PENDING |
| HW-BT-09 | BT reconnect | As BT-08 | Power the headset back on | PoC: endpoint stays `Faulted` and is usable after restart. Phase 06: automatic re-acquisition and re-sync | M, re-sync time (06) | PoC: playback after restart. 06: resumes without a session restart | PoC / 06 | PENDING |
| HW-BT-10 | Second BT radio | 2 BT adapters (internal + USB) | Inspect Device Manager; try to pair on each | Document whether Windows uses both (expected: one radio only) | Device state | Info | Info | PENDING |
| HW-BT-11 | USB BT transmitter dongles (E6) | 2+ dongles that enumerate as USB Audio, each paired to a headphone | P | Each dongle is its own USB endpoint; all play | M | G | PoC | PENDING |
| HW-BT-12 | E3: Intel SST offload path vs inbox path | Intel SST machine, 2 BT headphones | Run BT-02 on each driver path the user can select (manual opt-in; tester makes no driver edits) | Document whether the 2nd sink works on each path | Endpoint state, underruns | Info | PoC | PENDING |
| HW-BT-13 | E7: LE Audio / Shared audio coexistence | LE Audio headset; Windows Shared audio (opt-in) | Pair the LE Audio headset; test alongside a Classic headset; note the Shared audio state | Document coexistence; Shared audio disables other BT endpoints (documented) | Endpoint list | Info; enable Shared audio only on opt-in | Info | PENDING |
| HW-BT-14 | HFP triggered by another app (E5) | Headset with mic, + 1 other target | During `start`, open a voice app that uses the headset mic, then close it | Other endpoint continues; BT pipeline reports the change; Sonicast itself never opens a Communications stream | Lifecycle log, underruns on the other endpoint | No gap > 1 s on the other endpoints; clear status | PoC | PENDING |
| HW-BT-15 | E8: BT acoustic latency | 1 BT + 1 wired | HW-SYNC-01 procedure | Measured BT − wired offset | Median ± spread | Report as `Measured` | PoC | PENDING |

## Analog (AUX)
| ID | Scenario | Prerequisites / hardware | Steps | Expected | Metrics | Pass / fail | Phase | Status |
|---|---|---|---|---|---|---|---|---|
| HW-AUX-01 | 1 AUX headphone | Wired headphone in the 3.5 mm jack | P | Plays | M | G | PoC | PENDING |
| HW-AUX-02 | 2 headphones via passive splitter (A1) | Splitter + 2 headphones (ideally similar impedance) | `sonicast list`; P on that endpoint | **One** endpoint listed; both hear the same audio; a level drop is possible | Perceived level per headphone | Sonicast shows exactly 1 endpoint (pass); level notes are info | PoC | PENDING |
| HW-AUX-03 | Independent jacks on one board (A4) | Desktop with front and rear jacks; Realtek multistream (manual opt-in driver setting, revert afterwards) | `list`, then P | Separate endpoints with independent volume, or document that they are not separate | M | G if separate; Info otherwise | PoC | PENDING |
| HW-AUX-04 | AUX via separate USB sound cards (V2) | 2–3 USB sound cards + headphones | P | Each card is a separate endpoint | M | G | PoC | PENDING |
| HW-AUX-05 | Built-in speaker + AUX jack (V3) | Laptop | Plug in a headphone; `list` | Document: separate endpoints, or speakers mute (driver-dependent) | — | Info | Info | PENDING |
| HW-AUX-06 | Multichannel interface (A3) | Interface with ≥ 4 outputs | `inspect <i>` | One endpoint with N channels; channel-pair routing is a future feature | Channel count | Info | Info | PENDING |

## USB
| ID | Scenario | Prerequisites / hardware | Steps | Expected | Metrics | Pass / fail | Phase | Status |
|---|---|---|---|---|---|---|---|---|
| HW-USB-01 | 1 USB headphone | UAC headset | P | Plays | M | G | PoC | PENDING |
| HW-USB-02 | 2 USB headphones (U1) | 2 UAC devices | P | Both play | M | G | PoC | PENDING |
| HW-USB-03 | 3 USB headphones | 3 UAC devices | P | All play | M | G | PoC | PENDING |
| HW-USB-04 | 5 USB audio devices | 5 UAC devices (hub allowed) | P, run ≥ 60 s | All play | M, drift ppm per device | G | PoC | PENDING |
| HW-USB-05 | Multiple USB DACs, mixed sample rates | 2+ DACs at 44.1 / 48 / 96 kHz | P with the 1 kHz sine | All play at the correct pitch | M, formats | G and 1 kHz confirmed on the tuner | PoC | PENDING |
| HW-USB-06 | USB hub (bus- and self-powered) (U6) | Same devices behind one hub | P on each hub type | All play, or enumeration/bandwidth failure documented | M, Device Manager errors | G, or documented limit | PoC | PENDING |
| HW-USB-07 | USB unplug and replug | ≥ 2 targets including 1 USB | Unplug during playback, then plug back in | PoC: USB pipeline `Faulted`, others continue, usable after restart. 06: automatic re-acquisition | M | No gap > 1 s on the others | PoC / 06 | PENDING |

## Mixed devices
Expected result for every row: all targets audible. Record the measured offset with HW-SYNC-01 where indicated.

| ID | Scenario | Prerequisites / hardware | Steps | Expected | Metrics | Pass / fail | Phase | Status |
|---|---|---|---|---|---|---|---|---|
| HW-MIX-01 | BT + AUX | 1 BT, 1 wired | P + click track; HW-SYNC-01 | Both play; offset audible before calibration | M, measured offset | G; offset recorded | PoC | Simultaneous playback and audible offset confirmed; quantified offset PENDING |
| HW-MIX-02 | BT + USB | 1 BT, 1 USB | As MIX-01 | Both play | M, offset | G | PoC | PENDING |
| HW-MIX-03 | AUX + USB | 1 wired, 1 USB | As MIX-01 | Both play | M, offset | G | PoC | PENDING |
| HW-MIX-04 | BT + built-in speaker | Laptop | As MIX-01 (default output = a third endpoint, or `--allow-native`) | Both play | M, offset | G | PoC | PENDING |
| HW-MIX-05 | BT + HDMI | Monitor or TV with speakers | As MIX-01; note that HDMI sink latency is unknown to Windows | Both play | M, offset | G | PoC | PENDING |
| HW-MIX-06 | 2 BT + 2 AUX | AUX via independent endpoints | P | All 4 play | M | G or BT capacity finding | PoC | PENDING |
| HW-MIX-07 | 3 BT + 2 USB | — | P | All 5 play | M | G or BT capacity finding | PoC | PENDING |
| HW-MIX-08 | 5 mixed endpoints | Any | P | All 5 play | M | G | PoC | PENDING |
| HW-MIX-09 | 8 mixed endpoints | Any | P | All 8 play | M, CPU | G | PoC | PENDING |
| HW-MIX-10 | 10 mixed endpoints | Any | P | All 10 play | M, CPU | G | PoC | PENDING |
| HW-MIX-11 | 4 BT + 1 AUX | 4 A2DP headphones + 1 wired | P | All 5 play | M | G or BT capacity finding | PoC | PENDING |

## Synchronization measurement
| ID | Scenario | Prerequisites / hardware | Steps | Expected | Metrics | Pass / fail | Phase | Status |
|---|---|---|---|---|---|---|---|---|
| HW-SYNC-01 | Acoustic inter-device offset | 2 outputs, a mic or phone recorder, 1 Hz click track | Mic equidistant from both sources (or headphone cups against the mic); record ≥ 20 clicks; measure the time difference per click in an audio editor | Offset per pair | Median and spread (n ≥ 20), method | Reported as `Measured (acoustic, n, method)` | PoC | PENDING |
| HW-SYNC-02 | Drift over time | 2 independent endpoints (e.g. BT + USB) | Run 30 min; repeat HW-SYNC-01 at start and end; log the drift estimate | Drift in ppm | Estimated drift; measured offset change | Report both; flag if they differ by > 2× | PoC | PENDING |
| HW-SYNC-03 | Manual offset calibration | BT + wired | Set `--offset` to the measured offset; repeat HW-SYNC-01 | Residual offset smaller than before | Residual (measured) | Residual < uncalibrated offset (target < 10 ms; not required) | PoC | PENDING |

## Functional and reliability
| ID | Scenario | Prerequisites / hardware | Steps | Expected | Metrics | Pass / fail | Phase | Status |
|---|---|---|---|---|---|---|---|---|
| HW-FN-01 | Different sample rates | Targets at 44.1 / 48 / 96 kHz | P with the 1 kHz sine | Correct pitch on all | Formats | 1 kHz confirmed by the tuner on each; G | PoC | PENDING |
| HW-FN-02 | Different sample formats | 16-bit, 24-bit and float endpoints | P | All play | Formats | G | PoC | PENDING |
| HW-FN-03 | Different channel layouts | Stereo + mono + 5.1/7.1 endpoint | P with a left/right test clip | Stereo on front L/R; mono gets a downmix | Channels | Correct channel placement by ear; G | PoC | PENDING |
| HW-FN-04 | Repeated start/stop | 2 targets | Script 50 × (`start --duration 5`) | No failures, no leaks | Handles and memory before/after | All 50 succeed; handles within ±5 %; working set within ±10 % | PoC | PENDING |
| HW-FN-05 | Add endpoint during playback | 3 endpoints | PoC: stop, restart with 3 targets. 03+: add live | PoC: restart required. 03+: others uninterrupted | M | 03+: no gap > 1 s on the others | 03+ | PENDING |
| HW-FN-06 | Remove endpoint during playback (physical) | 3 targets including 1 USB or BT | Unplug or power off one target while running | That pipeline `Faulted`; others continue | M | No gap > 1 s on the others | PoC | PENDING |
| HW-FN-07 | Default device changes to a running target | ≥ 2 targets + 1 non-target default | During `start`, make target T the Windows default | T muted and reported `Native` (D-010); others continue; no echo | M, state log | Matches the expected result; no echo build-up | PoC | PENDING |
| HW-FN-08 | Recursion rejection (feedback) | HW-SAFE-00, no in-ear devices, low volume | `start --source endpoint:<e> --targets <e>,<f>` | Rejected with exit code 2 (rule R1); nothing rendered | Exit code, message | Exit code 2 and a clear reason | PoC | PENDING |
| HW-FN-09 | Per-endpoint volume | 2 targets | Restart with `--volume i1=0.3` (PoC); live slider (05) | Only that endpoint is quieter | Perceived level | Independent per endpoint | PoC / 05 | PENDING |
| HW-FN-10 | Buffer underrun under CPU load | 2 targets; CPU stress tool (e.g. a PowerShell busy loop on every core) | P; 100 % CPU on all cores for 2 min | Underruns counted and reported; recovery after the load stops | Underruns | Counter increments under load; ≤ 1 underrun per 5 min after the load stops | PoC | PENDING |
| HW-FN-11 | Overrun on one endpoint | 2 targets; PoC test hook that stalls one sink, or power off a BT target | Stall one pipeline for 5 s | Drop-oldest on that endpoint only | Overruns per endpoint | Other endpoint has no underrun increase | PoC | PENDING |
| HW-FN-12 | Extended playback (soak) | 2+ targets; attended at low volume | Run 8 h | Stable | Working set, handles, underruns, drift over time | After warm-up: working-set growth < 5 %; handles flat ±5 %; ≤ 1 underrun per hour per endpoint | 09 | PENDING |
| HW-FN-13 | Sleep and resume | 2 targets | Sleep during playback, then resume | No hang or crash; each pipeline is `Running` or `Faulted` with a logged reason within 10 s of resume | Lifecycle log | As expected | PoC | PENDING |
| HW-FN-14 | Partial endpoint failure | 3 targets | Unplug one target, or disable it in Device Manager (manual opt-in; re-enable afterwards) | That pipeline `Faulted`; others continue | M | No gap > 1 s on the others | PoC | PENDING |
| HW-FN-15 | Long silence | 2 targets | Pause all sources for 60 s, then resume | Capture resumes; no stuck pipeline; no noise during silence | M | Audio within 1 s of resume | PoC | PENDING |
| HW-FN-16 | Windows Audio service restart | Admin rights; **manual opt-in**; no other audio-critical app running | Restart the Audiosrv service during playback | Detected; pipelines `Faulted` with a reason (PoC) or recovered (06); no crash | Lifecycle log | No crash or hang | PoC / 06 | PENDING |

## Identity, lifecycle and performance
| ID | Scenario | Prerequisites / hardware | Steps | Expected | Metrics | Pass / fail | Phase | Status |
|---|---|---|---|---|---|---|---|---|
| HW-ID-01 | Endpoint ID stability (E-EP-*, U3) | 1 BT, 1 USB, built-in; 2 identical USB devices if available | Record IDs locally (never committed) across reconnect, USB port change, reboot, driver update and rename | Which IDs persist | Match / mismatch per event | Report match/mismatch only; no raw IDs | PoC | PENDING |
| HW-LC-01 | Event order and blocking time (E-LC-1/5) | 1 USB target + 1 other | Unplug the USB target mid-stream; log event times and Stop/Reset durations | Order and timing recorded | Event timestamps | No call blocks > 2 s; others unaffected | PoC | PENDING |
| HW-PERF-01 | CPU per stream, including `audiodg.exe` (PERF P1/P2, E-MD-1) | N = 1, 2, 3, 5, 8, 10 real endpoints where available | Record CPU of Sonicast and `audiodg.exe` and thread counts at each N for 2 min | Roughly linear scaling | CPU %, threads, MMCSS registration failures | Report the slope; MMCSS failures reported, not fatal | PoC | PENDING |

## Traceability (research experiment → test)
| Research experiments | Tests |
|---|---|
| E-CAP-1/2/4/5/6/7 | HW-CAP-01/04/07/03/05/02 |
| E-FB-1, E-FB-3 | HW-CAP-02, HW-CAP-07 |
| E-FB-2, E-FB-5 (recursion decay, doubling audibility) | Not scheduled: listening experiments that need a limiter; Phase 04, opt-in only |
| BT E1, E2, E3, E5, E6, E7, E8 | HW-BT-02, HW-BT-03…05, HW-BT-12, HW-BT-14, HW-BT-11, HW-BT-13, HW-BT-15 |
| U1, U3, U4, U6 | HW-USB-02…04, HW-ID-01, HW-USB-05, HW-USB-06 |
| V1, V2, V3 | HW-MIX-05, HW-AUX-04, HW-AUX-05 |
| A1, A3, A4 | HW-AUX-02, HW-AUX-06, HW-AUX-03 |
| E-EP-*, E-LC-1/5 | HW-ID-01, HW-LC-01 |
| E-MD-1, PERF P1/P2 | HW-PERF-01, SIM-01/02 |
| E-MD-2, E-MD-3, E-MD-6, E-MD-7, SYNC Q3 (RATEADJUST and MMCSS A/B) | Phase 04 engineering experiments, not PoC acceptance |

## Phase 03 Windows smoke test

Pending on the Phase 03 branch. From its Windows checkout, run the standard Release builds and both Windows test filters above. After HW-SAFE-00, keep AirPods out of your ears and AUX at low volume. Execute:

```powershell
dotnet run --project src/Sonicast.Cli -c Release --no-build -- list
$bt = Read-Host 'AirPods stereo endpoint index'
$aux = Read-Host 'AUX endpoint index'
dotnet run --project src/Sonicast.Cli -c Release --no-build -- start --source tone --targets $bt $aux --amplitude 0.05 --duration 10 --stats 2
```

Verify low-level tone on both outputs and final diagnostics after shutdown. Then run the three Phase 02B regression commands above for system capture, native-output exclusion and R1 rejection, following their separate default-output prerequisites. Do not use `--allow-native` to bypass the test. Repeat one safe start/stop, stopping early with Ctrl+C, and record any stalls, duplicate playback or cleanup warnings. These are this phase's hardware smoke checks, not an acoustic synchronization test.

The dependency-free [synthetic benchmark harness](../tools/Sonicast.Core.Benchmarks/README.md) can be run separately. It uses no audio devices. On a Linux host where the MTP named pipe cannot be created, run the built portable xUnit executable directly: `dotnet tests/Sonicast.Core.Tests/bin/Release/net10.0/Sonicast.Core.Tests.dll`.

## Phase 04 hardware validation

**PENDING (manual).** Check the exact tested commit. Use two independently enumerated render endpoints, low device levels, and no in-ear devices for an initial tone. Do not change Windows routing, install drivers, or enable microphone capture as part of this procedure. Record only redacted diagnostics.

```powershell
dotnet restore Sonicast.slnx
dotnet build Sonicast.slnx -c Release --no-restore -warnaserror
dotnet test --project tests/Sonicast.Core.Tests/Sonicast.Core.Tests.csproj -c Release --no-build
dotnet test --project tests/Sonicast.Audio.Windows.Tests/Sonicast.Audio.Windows.Tests.csproj -c Release --no-build --filter-not-trait "Category=Hardware"
dotnet test --project tests/Sonicast.Audio.Windows.Tests/Sonicast.Audio.Windows.Tests.csproj -c Release --no-build --filter-trait "Category=Hardware"
$cli = 'src/Sonicast.Cli/bin/Release/net10.0-windows/sonicast.dll'
dotnet $cli list
$a = Read-Host 'First managed endpoint index'
$b = Read-Host 'Second managed endpoint index'
dotnet $cli start --source tone --targets $a $b --amplitude 0.03 --duration 10 --stats 2
dotnet $cli start --source tone --targets $a $b --amplitude 0.03 --duration 10 --stats 2 --sync
```

1. Run the tone A/B without and with sync for AirPods + AUX, then separately try two Bluetooth devices, Bluetooth + USB, and mixed endpoints as availability allows. Neither signal nor hardware limits should be inferred from simulated counts. Confirm both are audible; record queue, correction, state and xrun changes.
2. To measure relative acoustic delay with both outputs managed, manually record repeated low-volume transient bursts on a **shared-clock two-channel external recorder**, one microphone close to each output. Use the same placement and gain on each pass. Short tone onsets (`--duration 0.2`) or a repeatable click clip from an existing isolated source may be used; leave at least a second between transients and use at least 10 replicates. Detect each onset by a short-window envelope or cross-correlation, not raw tone phase. Use equal microphone distances or subtract path differences (~2.9 ms/m); measure recorder channel bias by feeding the same sound or swapping channels. Record sample rate, method, median signed skew, p95 absolute skew, maximum and uncertainty (event spread, recorder channel offset and placement). A single microphone picking up both devices cannot separate near-coincident arrivals reliably. See [NIST delay-measurement examples](https://nvlpubs.nist.gov/nistpubs/ir/2018/NIST.IR.8206.pdf).
3. Delay the faster output by the measured signed difference in magnitude. Substitute the **measured value** in `dotnet $cli calibrate set --profile airpods-aux --endpoint $a --delay-ms 120 --uncertainty-ms 5` and retest using `dotnet $cli start --source tone --targets $a $b --sync --profile airpods-aux --amplitude 0.03 --duration 10 --stats 2`. Here `$a` must be the faster endpoint; `120` and `5` are examples, not measured offsets.
4. Repeat system Mirror Mode as its own case: with AUX already the native output and AirPods a non-native target, run `dotnet $cli start --source process --targets $b --sync --duration 30 --stats 2` (assumes `$b` is AirPods). Use a low-volume local clip. Verify no double playback at AUX and that only native audio remains after stop. This **cannot** validate acoustic sync with native AUX. If an independent isolated source route already exists, use `--source "endpoint:${sourceIndex}"` with that ID excluded from targets, and verify no other audible source path before measuring.
5. On an attended, low-level setup, run the chosen managed test for up to 60 minutes (`--duration 3600 --stats 30`), logging software snapshots and taking repeated acoustic measurements at start, mid-run and end. Do not equate a stable software queue with acoustic sync. Reconnects/codec changes require re-measurement. Stop on unexpectedly loud audio, repeated faults or feedback; do not enforce a claim of 5–10 ms without data.

## Phase 06 lifecycle validation

Run the standard solution commands first. Desktop lifecycle tests use synthetic capture and in-memory render sinks for dynamic attachment, notification-driven catalog changes, invalidation, retry budgets, source replacement, suspend/resume, native protection and resource retirement.

For physical checks, apply HW-SAFE-00 first and ask the maintainer to perform each physical intervention. Switch on available managed outputs in the desktop device list. Use the existing Windows default as the native path and avoid deliberate system routing changes unless separately authorized. Keep start and stop times, endpoint counts, route-state transitions and audible observations. Keep personal device names and endpoint IDs out of committed results.

| Check | Procedure | Result to record |
|---|---|---|
| Bluetooth, AUX and USB hot-plug | Unplug, power off or disconnect a selected non-default output. Reconnect it while the session is still armed. | Device state and recovery time. Report continuity only on a second managed output that was actually monitored. |
| Dynamic output set | Connect and Disconnect an available output while another managed output plays. Repeat a few times. | The other output keeps playing; capture and its healthy render session keep their generation. |
| All selected outputs absent | Remove the selected outputs and return them. | The desktop shows waiting and reconnects eligible selections. |
| Default output change | Observe a change caused by a device transition, or have the maintainer perform an approved change. | The new native output plays directly and its managed stream is protected. |
| Sleep and wake | With a selected route, the maintainer sleeps Windows and wakes it after a short interval. | Streams close on suspend and reopen on the same selected routes when Windows makes them available. |
| Soak and cleanup | Keep two managed outputs running for at least 30 minutes with the maintainer present, then stop. | Playback length, route faults, buffer counters, working set and handles before playback and after stop. Record actual observations. |

See the [Phase 06 report](phases/PHASE-06.md) for completed and pending cases.

## Phase 07 resource and release checks

Use a Release build and close other heavy workloads. Record the host, build type and every run, not only the best one.

| Check | Procedure | Result to record |
|---|---|---|
| Startup | Launch the app five times; time from process start to the first main window handle. Compare a `dotnet build` output with a `dotnet publish -r win-x64` output. | Median and range per build. |
| Idle | Wait 30 s after the window appears, then sample process CPU time, private bytes, working set, handles and threads over 60 s. | CPU seconds per minute and the counters. |
| Active session | Cast to one output for at least 60 s with the window visible. Without approval for audible playback, use only an endpoint that Windows already reports as muted at volume 0, confirm that state before and after, and change no Windows setting. | CPU as a share of one core and of all CPUs, the counters, and the muted state. |
| Repeated Start/Stop | Drive Start and Stop through UI Automation, 400 ms each, in batches of 40, and sample 20 s after each batch. | Private bytes and handles per batch. A steady rise across batches is a defect. |
| Rapid reconnect | While idle, unplug and replug a wired output within a second, then change its Windows volume with the keyboard. Repeat while casting. | Whether the row follows the Windows volume after the reconnect. |
| Simulated outputs | Paced benchmark with 2, 3 and 5 outputs (see the [benchmark README](../tools/Sonicast.Core.Benchmarks/README.md)). | Process CPU, underruns, overruns, drops and end-window corrections. Label as simulated. |

See the [Phase 07 report](phases/PHASE-07.md) for results.

## Phase 08 installer validation

`packaging/windows/Test-Installer.ps1` runs on a disposable Windows machine after `Build-Release.ps1 -UpgradeBaseline`. The release workflow runs it on a fresh GitHub-hosted runner. It never starts casting, so no audio is played. It refuses to run where Sonicast is installed or has settings.

| Area | Automated checks |
|---|---|
| Artifacts | SHA-256 values, portable ZIP contents, self-contained runtime, no debug symbols, product version |
| Clean install | Default per-user folder, Start Menu shortcut, no Desktop shortcut unless selected, Windows Settings entry, app window opens using its own runtime |
| Running app | Setup refuses while Sonicast is open; closing the window exits with no leftover process |
| Upgrade and reinstall | Chosen folder and shortcut kept, version updated, settings and calibration files unchanged, saved setting still applied |
| Uninstall | Program folder, shortcuts and registration removed, user data kept |
| Stability | No Sonicast crash in the Application event log |

Result on 2026-12-13, Windows Server 2025 runner, commit `b4bd26e`: 53/53 PASS ([run](https://github.com/MahammadPiriyev/sonicast/actions/runs/49109267209)). Local hardware-independent Release suite for the same commit: 512/512 PASS; non-audible device cases: 11/11 PASS (run before the test-only change).

Manual checks on a consumer Windows 11 PC, which the server-based runner does not replace. Results are as reported by the maintainer on 2026-12-13 for the locally built installer of `b4bd26e`; they were confirmed as a whole, without per-device details or measurements.

| Check | Result |
|---|---|
| Install with the wizard, including the launch and Desktop shortcut options; wizard readable | PASS (maintainer-reported) |
| Start menu, taskbar and tray icons | PASS (maintainer-reported) |
| Add an output, play audio, device volume, mute and Master | PASS (maintainer-reported) |
| Wired fast unplug and replug restores sound and volume | PASS (maintainer-reported) |
| 30-minute audible session with two outputs | PASS (maintainer-reported) |
| Uninstall from Settings > Apps while the app is in the tray; settings kept | PASS (maintainer-reported) |
| Download the installer with a browser and start it (SmartScreen wording) | PENDING: needs a published or downloaded file |
| Wizard and icons at higher display scaling and in both Windows themes | PENDING |

## Phase 04 final physical validation (tests A–H, M)

**Partly checked by ear.** The [Phase 04 report](phases/PHASE-04.md#physical-session-wired--bluetooth-by-ear) records tests A–C and the pending checks. Every step that plays sound needs the maintainer's explicit go-ahead. No microphone is used by Sonicast; a phone or external recorder is used only for measurement and nothing is stored by Sonicast.

Safety: start every tone with device volumes at 10–20 %, `--amplitude 0.03`, and the in-ear device **out of the ear** for the first second; stop with Ctrl+C on anything loud. Do not change Windows settings except where a step says so, and note the original value first so it can be restored.

### Setup

```powershell
dotnet build Sonicast.slnx -c Release -warnaserror
$cli = 'src/Sonicast.Cli/bin/Release/net10.0-windows/sonicast.dll'
dotnet $cli list                      # connect the Bluetooth headphones first
$aux = Read-Host 'Index of the wired (AUX) headphones'
$bt  = Read-Host 'Index of the Bluetooth headphones (stereo "Headphones" endpoint, not "Headset")'
$spk = Read-Host 'Index of the built-in speakers'
dotnet $cli diagnose                  # records engine periods per endpoint; not audible
```

### Measurement method (relative acoustic offset and A/V offset)

Follow [ACOUSTIC-CALIBRATION §3.7](research/ACOUSTIC-CALIBRATION.md): put both outputs next to each other in front of a phone recording slow-motion video (240 fps, about 4.2 ms per frame) or a two-channel recorder with one microphone per output at equal distance. Use short tone bursts (`--duration 0.2`, repeated at least 10 times) or a click/flash sync test video. For each output, find the onset and report the median signed offset, p95 of the absolute offset, the maximum, and the uncertainty (frame interval, placement, onset spread). Results are **Measured** only when obtained this way; everything Sonicast prints is a software figure.

### Test A — baseline without synchronization

```powershell
dotnet $cli start --source tone --targets $aux $bt --amplitude 0.03 --duration 10 --stats 2
```
Record: the audible offset (which output is earlier) and the measured offset (≥ 10 bursts). Expected: Bluetooth audibly late.

### Test B — audio-to-audio synchronization (automatic)

```powershell
dotnet $cli start --source tone --targets $aux $bt --amplitude 0.03 --duration 60 --stats 5 --sync
```
Record: sync state per endpoint (should reach a software lock), latency stages and their evidence labels, under/overruns, measured offset. Expected: drift held; the residual offset is mostly the Bluetooth transport/codec delay, which Windows does not report.

### Test C — manual calibration

Use the offset measured in A/B. Store it as the Bluetooth output latency beyond the OS stream:
```powershell
dotnet $cli calibrate set --profile pair --endpoint $bt --output-latency-ms <measured> --output-latency-kind measured --uncertainty-ms <u>
dotnet $cli calibrate set --profile pair --endpoint $aux --output-latency-ms 0 --output-latency-kind estimated
dotnet $cli start --source tone --targets $aux $bt --amplitude 0.03 --duration 60 --stats 5 --sync --profile pair
```
Fine trims (residual after calibration) use `--delay $aux=<ms>` (requires `--sync`). Record the residual measured offset. Target: ≤ 10 ms, ideally ≤ 5 ms; report the real value either way.

### Ear method: beeps and lateralization (manual vs automatic, no phone)

`--beep` plays a 1 kHz, 40 ms beep every second (raised-cosine edges, `--amplitude 0.03`). Two ways to judge the offset by ear:
- **Side by side:** two outputs near each other. Above about 15–20 ms a beep sounds doubled ("flam"); above 50 ms it is a clear echo.
- **Lateralization (more precise):** one AirPod in the left ear, one AUX earcup on the right ear. Beeps appear to come from the **earlier** side; when they sound centred, the outputs agree within a few milliseconds.

1. Automatic only (Test B with beeps):
   ```powershell
   dotnet $cli start --source tone --beep --targets $aux $bt --amplitude 0.03 --sync --duration 30 --stats 5
   ```
   Record which side is earlier and whether the beeps are doubled.
2. Manual search: delay the earlier (wired) output until the beeps centre. Start with 100, 150, 200 ms, then narrow in 10 ms and 5 ms steps:
   ```powershell
   dotnet $cli start --source tone --beep --targets $aux $bt --amplitude 0.03 --sync --duration 20 --delay "$aux=150"
   ```
   The centred value `D` is the Bluetooth output latency beyond what Windows reports, by ear.
3. Store it as an estimated output latency and let automatic alignment apply it (no `--delay`):
   ```powershell
   dotnet $cli calibrate set --profile ear --endpoint $bt --output-latency-ms D --output-latency-kind estimated --uncertainty-ms 5
   dotnet $cli start --source tone --beep --targets $aux $bt --amplitude 0.03 --sync --profile ear --duration 30 --stats 5
   ```
   Pass if it sounds as centred as step 2 and stats show `sync-offset` on the wired output close to `D`.
4. Real application audio: play a song or video; capture with `--source app:<pid>` or (Test M) a muted source endpoint, using the same profile.

The ear method is **Estimated**. Use the phone method above to record a **Measured** value.

### Test D — automatic compensation with mixed manual/automatic endpoints

Repeat C with a third managed endpoint if available (for example `$spk`, when it is not the captured source) where only one endpoint has a calibration entry. Every endpoint must still receive its own automatic alignment; record the `sync-offset` stage per endpoint.

### Test M — driverless Managed Mode (prerequisite for E and H)

Goal: every audible output is played by Sonicast, so nothing reaches the ears un-delayed. See [MANAGED-MODE](research/MANAGED-MODE.md).
1. Note the current default output and the speakers' volume/mute state.
2. In Windows Sound settings, make the **speakers** the default output and **mute** them (manual, reversible).
3. Play a low-volume clip in a browser, then:
   ```powershell
   dotnet $cli start --source endpoint:$spk --targets $aux $bt --sync --profile pair --duration 60 --stats 5
   ```
4. Pass if the clip is heard on AUX and Bluetooth only, with no sound from the speakers. If AUX/Bluetooth are silent while the speakers are muted, endpoint loopback is post-mute on this device; record that, unmute, and set the speakers volume to 0 instead (repeat).
5. Variant, one application only: find the browser's main process ID and capture just its tree:
   ```powershell
   $app = (Get-Process msedge | Where-Object MainWindowHandle -ne 0 | Select-Object -First 1).Id
   dotnet $cli start --source "app:$app" --targets $aux $bt --sync --profile pair --duration 60 --stats 5
   ```
   With the browser routed to the muted speakers, only the browser is managed. Record whether muting the speakers or the browser's volume-mixer slider changes the captured level (process-loopback volume position is undocumented).
6. Restore the original default output, volume and mute state.

### Test E — YouTube / video lip-sync

With the Managed Mode setup from M, add `--mode video`:
```powershell
dotnet $cli start --source endpoint:$spk --targets $aux $bt --sync --mode video --profile pair --stats 5
```
1. Play an A/V sync test video (flash + click). Measure the audio-to-video offset on AUX and on Bluetooth with the phone method; compare with the offset Sonicast prints (Calibrated only when every endpoint is calibrated).
2. Browsers cannot take an external audio offset, so expect video to be early by about the printed offset. For a local file in mpv, apply the printed offset as `--audio-delay=-<offset in seconds>` (mpv: positive values delay the audio, negative values delay the video) and measure again.
3. Target: absolute A/V offset ≤ 20 ms where a player offset is applied; report the uncompensated browser value as a limitation.

### Test F — long-duration playback

```powershell
dotnet $cli start --source endpoint:$spk --targets $aux $bt --sync --profile pair --duration 3600 --stats 30
```
Attended, low volume. Record drift (ppm) per endpoint, correction range, lock state, under/overruns, working set at start/middle/end, and the measured offset at 0, 30 and 60 minutes. Pass: no sustained under/overruns, bounded memory, offset change ≤ 5 ms over the hour.

### Test G — mixed endpoints

Repeat B/C with every additional endpoint available (USB, HDMI, a second Bluetooth device). Bluetooth + Bluetooth depends on the radio and driver (X-2); a refused second stream is a capacity finding, not a Sonicast defect.

### Test H — pause, resume, seeking

During E (and with `--mode low-latency` once), pause for 10 s, resume, seek forward and back several times. Record re-lock time, clicks/pops, under/overruns and whether the offset returns to the calibrated value.

### Result template

| Test | Endpoints | Mode | Measured offset median / p95 / max (ms) | Uncertainty | Under/overruns | Notes |
|---|---|---|---|---|---|---|
| A | wired AUX + Bluetooth earbuds | no sync, tone | not measured | — | 0/0 | Bluetooth starts about 0.4 s later; offset not noticed on a continuous tone |
| B | same | synchronized, beeps | not measured | — | 0/0 | software lock about 20 s, ±50 ppm; no echo heard |
| C | same | synchronized, beeps, wired delayed 150 / 200 ms | not measured; by ear about 150–200 ms (estimated) | ±25 ms (ear) | 0/0 | no audible offset at either value |
