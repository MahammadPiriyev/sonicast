# FEASIBILITY-REPORT — Sonicast Phase 01 consolidated conclusion

Integrates Workstreams A/B/C and the independent technical and QA reviews (findings resolved; see phases/PHASE-01.md §8). Date: 2026-12-12.
**No physical hardware experiment has been performed.** Every conclusion below rests on documentation and reasoning; hardware-dependent items stay provisional until the Phase 02+ tests in [TESTING.md](../TESTING.md) are executed manually.

## 1. Overall decision: **CONDITIONAL GO**

User-mode, driverless N-endpoint routing on Windows is supported by documented APIs: each render endpoint is an independent WASAPI target, process loopback can exclude Sonicast's own audio, and endpoint lifecycle notifications exist. The conditions are:
1. **E-CAP-1:** process-loopback EXCLUDE must capture the audio the user expects (scope across endpoints). Endpoint loopback is a documented fallback if it does not.
2. **Two-endpoint physical acceptance:** at least two independently accessible outputs must play simultaneously on real hardware (Phase 02 exit).
3. **Bluetooth multi-sink** is experiment-gated. It is not a precondition for the project, but it is a precondition for any Bluetooth multi-headphone claim.

A GO does **not** mean every configuration has been verified.

## 2. Conclusions by area

| Area | Conclusion | Evidence (documented) | What remains |
|---|---|---|---|
| Basic user-mode multi-endpoint routing | **GO** | Independent endpoints + shared-mode render clients per endpoint (WINDOWS-AUDIO, MULTI-DEVICE-RENDERING) | Practical glitch-free stream count (E-MD-1) |
| Two-device routing | **GO** (subject to Phase 02 hardware test) | 1 BT + 1 wired/USB/HDMI is a documented-capability row (MULTI-DEVICE-COMPATIBILITY #22, #27) | HW-MIX-01 |
| Multi-Bluetooth (2–3 Classic headphones) | **CONDITIONAL GO**, experiment-gated | Each paired device is a separate endpoint (documented); multi-sink A2DP neither documented nor denied for Windows 11; only a 2021 community quote (Win10 1607) says no | E1/E2, E3 (Intel SST offload), HW-BT-02/03 |
| 4–5 simultaneous Bluetooth headphones on one radio | **NOT GUARANTEED — treat as UNKNOWN/HARDWARE DEPENDENT** | One radio per Windows stack (documented); ≤ 7 active Classic links (secondary sources); airtime estimated marginal at 4–5 SBC-HQ streams (inference) | HW-BT-04/05. Recommended alternative: USB Bluetooth transmitter dongles (one USB endpoint each) — HW-BT-11 |
| ≥ 8 Classic headphones on the inbox stack | **NO-GO** via one radio | Piconet limit + one radio | Only via external transmitters |
| Multiple independently addressable AUX outputs | **GO with additional hardware** | Separate USB sound cards/DACs/interfaces are separate endpoints (UAC1/UAC2 inbox drivers). A one-jack laptop needs extra adapters | HW-AUX-03/04 |
| Multiple headphones sharing one AUX output | **Works physically, NOT independently addressable** | Splitter/distribution amp = one endpoint; identical signal; no per-headphone control | Present honestly in UI (D-019) |
| Multiple USB devices | **GO** (hardware dependent at higher counts) | Inbox UAC drivers; isochronous bandwidth first-come-first-served (documented) | HW-USB-02…06; controller/hub limits unknown |
| Mixed BT + AUX + USB + HDMI | **CONDITIONAL GO** | No transport-specific pipeline needed; bounded by weakest component (BT multi-sink) | HW-MIX-*; HDMI sink delay unknown to Windows |
| Dynamic N-endpoint architecture | **GO** | No documented endpoint cap; design has no fixed limits (D-013) | Measured scaling (SIM-01/02, E-MD-1) |
| Cross-device synchronization | **CONDITIONAL GO** | Delay-to-slowest + drift correction are established techniques (SYNCHRONIZATION); Windows does not expose Bluetooth codec/air latency | Acoustic measurement (Q1), drift actuator choice (D-016) |
| Driverless installation | **GO** | Process loopback + WASAPI need no driver; NAudio is managed (MIT) | Protected/exclusive-mode content is never capturable (documented limitation) |
| Future Auracast integration | **DEFERRED** | No documented general app-level Auracast source API; Microsoft "Shared audio" (2 LE Audio accessories, select PCs) disables other BT endpoints | Revisit when a public API exists (D-022) |

## 3. Recommended architecture
Process-loopback capture (EXCLUDE self) → canonical float32 stream with QPC timestamps → single-writer broadcast ring → N independent endpoint pipelines (read cursor, channel map, gain, delay offset, drift control [Phase 04], WASAPI shared-mode event-driven render client with `AUTOCONVERTPCM`) → render endpoints. Details: [ARCHITECTURE.md](../ARCHITECTURE.md); decisions D-007…D-025 in [DECISIONS.md](../DECISIONS.md).

**Main alternatives:** endpoint loopback of a dedicated non-target source endpoint (fallback 1); a user-installed virtual cable as source (fallback 2); own resampler instead of RATEADJUST (D-016).

## 4. Critical risks
| Risk | Impact | Mitigation |
|---|---|---|
| Windows 11 / Intel SST refuses a 2nd concurrent A2DP stream | Multi-BT headphones impossible on the stock radio | USB BT transmitter dongles; honest UI capability reporting; E1/E3 early in Phase 02 |
| EXCLUDE scope is default-endpoint only | Apps on other endpoints missed | Show capture scope; fallback 1 |
| Audio doubling on the native endpoint | Echo-like doubling | D-010 native-endpoint rules |
| Bluetooth latency invisible to APIs | Software-only sync is inaccurate for BT | Manual offsets (MVP); microphone calibration (later) |
| Other apps open a headset microphone (HFP switch) | Quality drop / endpoint reconfiguration | Detect and report; never trigger it ourselves |
| Endpoint IDs change after driver updates | Saved selections lost | Match by ID, then StableId/ContainerId + name heuristics; ask user |
| Real-time glitches with many endpoints | Dropouts | Zero-allocation audio path, MMCSS, per-endpoint isolation; measure |

## 5. MVP boundaries (Phase 02 PoC)
In: endpoint enumeration, dynamic target list, process-loopback capture (endpoint-loopback fallback), fan-out, independent pipelines, Windows format conversion, feedback rules, start/stop, diagnostics, clean disposal, drift **measurement**.
Out: drift correction, automatic calibration, GUI, hot-add during playback (restart instead), channel-pair routing, LE Audio/Auracast features, installer.

## 6. Phase 02 prerequisites
1. User approval of Phase 02.
2. SDK decision executed: install .NET 10 SDK manually (`winget install Microsoft.DotNet.SDK.10`) **or** accept SDK 11 with `global.json` Option A (D-008).
4. Hardware for the acceptance test: Sonicast must render to ≥ 2 endpoints. Because the default output is the uncontrollable *native* endpoint (D-010), the system-capture test needs a third endpoint as the default, or `--allow-native` (accepting doubling). The internal `--source tone` test needs only 2 endpoints (PHASE-02-PLAN §2).

## 7. Required physical tests (summary)
Minimum for Phase 02 exit: HW-SAFE-00, HW-POC-01, HW-POC-02, HW-CAP-01 (E-CAP-1), HW-CAP-02, HW-FN-07/08 (feedback), HW-FN-04 (start/stop leak), HW-FN-06 (removal). Extended: HW-BT-02…05, HW-BT-11, HW-USB-*, HW-MIX-06…10. All currently **PENDING**.

## 8. Remaining uncertainties
Listed as X-1…X-5 in DECISIONS.md plus: MMCSS thread limits, USB controller device limits, HDMI sink latency, AVRCP absolute volume per headphone, LE Audio unicast multi-sink support in Windows.
