# Phase 01 — Research and Feasibility

**Status:** Complete — **CONDITIONAL GO**. Awaiting explicit user approval for Phase 02.
**Date:** 2026-12-12. Research and design only: no code, no SDK/NuGet/driver installs, and no Windows audio or Bluetooth settings were changed.

## 1. Objectives
- Establish whether user-mode, driverless, N-endpoint audio routing on Windows is feasible.
- Determine the Bluetooth, AUX, USB and mixed-device boundaries.
- Choose the capture and feedback-prevention strategy, synchronization approach and technology stack.
- Prepare the Phase 02 PoC plan and the hardware test matrix.

## 2. Deliverables
| Deliverable | Path | Owner |
|---|---|---|
| Windows audio architecture | research/WINDOWS-AUDIO.md | Workstream A |
| Bluetooth scalability | research/BLUETOOTH-SCALABILITY.md | A |
| Multi-AUX | research/MULTI-AUX.md | A |
| USB and mixed devices | research/USB-AND-MIXED-DEVICES.md | A |
| Compatibility matrix (31 rows) | research/MULTI-DEVICE-COMPATIBILITY.md | A |
| Audio capture | research/AUDIO-CAPTURE.md | Workstream B |
| Feedback prevention | research/FEEDBACK-PREVENTION.md | B |
| Multi-device rendering | research/MULTI-DEVICE-RENDERING.md | B |
| Endpoint abstraction | research/ENDPOINT-ABSTRACTION.md | B |
| Device lifecycle | research/DEVICE-LIFECYCLE.md | B |
| Library / .NET evaluation | research/LIBRARY-EVALUATION.md | B |
| Synchronization | research/SYNCHRONIZATION.md | Workstream C |
| Performance and scalability | research/PERFORMANCE-AND-SCALABILITY.md | C |
| Existing solutions | research/EXISTING-SOLUTIONS.md | C |
| Academic potential | research/ACADEMIC-POTENTIAL.md | C |
| Feasibility report | research/FEASIBILITY-REPORT.md | Integration |
| Phase 02 plan | phases/PHASE-02-PLAN.md | Integration |
| Hardware test matrix | TESTING.md | Integration (QA-reviewed) |
| Decisions D-007…D-025 | DECISIONS.md | Integration |
| Architecture update | ARCHITECTURE.md | Integration |

## 3. Acceptance criteria
- [x] All 18 requested documents exist.
- [x] Each significant claim carries a source and a confidence level. Documented facts, proposals, hypotheses and hardware-dependent assumptions are labelled separately.
- [x] No configuration is classified as physically verified, and no measured numbers are claimed.
- [x] Every open decision (O-001…O-008) is resolved or converted into an experiment-gated question (X-1…X-5).
- [x] Independent technical and QA reviews are done, and material findings are resolved (§8).
- [x] No application code, scaffolding, installs or system changes.

## 4. Dependencies
Phase 00 (approved and committed as `07ad667`).

## 5. Work summary
- Research ran as three parallel workstreams (A, B, C; see §2) with disjoint file ownership.
  Some of Workstream C's late citations could not be re-checked and are marked unverified.
- The B/C conflict on the drift actuator was resolved in D-016, and the synthesis documents were written afterwards.
- Reviews: a technical review (accuracy and consistency) and a QA review of the test matrix (§8).

## 6. Environment verification (re-run 2026-12-12)
| Item | Result |
|---|---|
| OS | Windows 11 Pro, 10.0.26300 |
| PowerShell / Git | 7.7.1 / 2.45.2 |
| .NET SDKs | 9.0.200 (end of support), 11.0.100 — no 10.0.x SDK |
| .NET runtimes | include Microsoft.NETCore.App and WindowsDesktop.App 10.0.15 and 11.0.0 |
| Targeting packs | Microsoft.NETCore.App.Ref and WindowsDesktop.App.Ref 10.0.15 and 11.0.0 present |
| Workloads | none |

## 7. Local hardware observations (read-only; identifiers withheld)
Commands used: `Get-PnpDevice` (classes Bluetooth, AudioEndpoint, MEDIA), `Get-CimInstance Win32_SoundDevice` / `Win32_PnPSignedDriver`, `Get-PnpDeviceProperty`, `Get-Service`.

| Observation | Value |
|---|---|
| Bluetooth radios | **1**: Intel Wireless Bluetooth, USB-attached internally, driver 23.160.0.9 (2025-07-20) |
| Bluetooth audio offload | Intel Smart Sound Technology for Bluetooth Audio present (also Intel SST for USB Audio) |
| Paired BT audio devices | 1 (AirPods Pro): A2DP "Headphones" endpoint active; HFP "Headset" endpoint not present while A2DP is active |
| Sound controllers | Realtek HD Audio; Intel SST (BT, USB) |
| Active render endpoints | 2: Realtek speakers and AirPods Pro headphones (+1 active capture: Realtek mic array) |
| Known but not present endpoints | Realtek headphone jack, HDMI/DP display audio (monitor), wired/USB "EarPods" headset, AirPods hands-free endpoints |
| USB audio devices attached | none |
| Audio services | Audiosrv, AudioEndpointBuilder running (Automatic); bthserv, BTAGService, BthAvctpSvc running (Manual) |

Additional static observations from Workstream B (read-only registry/PnP):
- The active AirPods endpoint is exposed through the Intel SST offload driver path (enumerator `INTELAUDIO`, not `BTHENUM`). Transport detection by enumerator name is therefore unreliable.
- The same headset appears under different endpoint IDs through different driver paths.

**Unknown capabilities (not inferable from model identification):**
- the maximum number of concurrent A2DP streams on this radio and with SST offload;
- LE Audio and Shared-audio eligibility;
- whether the laptop's speakers and headphone jack can play concurrently (driver-dependent);
- HDMI sink latency.

## 8. Independent review findings (after the workstreams finished)

### Technical review — verdict **APPROVE WITH CHANGES**
No fabricated-looking URLs, no number presented as measured, R1–R10 present, CLI and project names consistent, no sensitive data. Findings and resolution:

| # | Finding | Resolution |
|---|---|---|
| HIGH-1 | Acceptance test conflicted with the D-010 native rule: the suggested 2 endpoints included the default output, which gets rejected | PHASE-02-PLAN §2/§10: `--source tone` test (HW-POC-01) plus system capture with a 3rd endpoint or `--allow-native` (HW-POC-02) |
| HIGH-2 | Hidden fixed limit `ReaderSlot[MaxEndpoints]` violated D-013 | MULTI-DEVICE-RENDERING: copy-on-write reader array, no maximum |
| MED-1 | R1 contradicted itself (sibling heuristic hard block vs warning) | R1 = exact-ID hard block; sibling handling moved to R4 as a warning |
| MED-2 | "Native" defined differently in R3 and D-010 | One PoC definition (default render endpoint, Console/Multimedia role) in R3, D-010 and ARCHITECTURE |
| MED-3 | HW-FN-14 used Sound-settings disable, which does not invalidate a running stream | Unplug, or disable in Device Manager (opt-in) |
| MED-4 | FN-07/FN-08 behaviour undefined | Defined in D-010 and PHASE-02-PLAN §7 (mute + report `Native`; R1 rejection with exit code 2) |
| MED-5 | Capture format undefined; NAudio defaults to 44.1 kHz | Request 48 kHz float32 stereo; log the accepted format (D-016) |
| MED-6 | MMCSS 32-thread cap not reflected in the decisions | D-015: registration failure is non-fatal; fakes do not register |
| MED-7 | Plan unit-tested R1–R10, but several are principles | Unit tests cover R1–R5 and R8; the rest are verified by review |
| MED-8 | `diagnose` running during playback conflicts with single-instance | Procedure P uses `start --stats` |
| LOW-1..3, NIT | Experiment ID collisions; research not marked superseded by D-016; minor contradictions; four different latency labels | Fixed: prefixed IDs, superseded notes, AUDIO-CAPTURE wording, X-4 → E-CAP-5, ±5 % handle criterion, three latency labels |
| Suspicions | Loopback data format (mix vs device format); QPC ppm wording; SetSampleRate thread restriction | Flagged inline in the research files for re-verification (not resolved by desk research) |
| PoC cuts | Remove watchdog/Recovering, ContainerGrouping, separate NativeEndpointPolicy | Accepted (deferred to Phase 03+). `diagnose`, `--volume` and `--offset` kept because they are cheap and needed for HW-CAP-01, HW-FN-09 and HW-SYNC-03 |

The reviewer did not read in full: EXISTING-SOLUTIONS, ACADEMIC-POTENTIAL, LIBRARY-EVALUATION, MULTI-AUX, USB-AND-MIXED-DEVICES, WINDOWS-AUDIO, ENDPOINT-ABSTRACTION. Their technical claims were therefore only grep-sampled. This is a **residual review gap**.

### QA — hardware matrix review
All requested categories were covered, but rows needed specific criteria. Resolution (TESTING.md rewritten):
- added a safety section and HW-SAFE-00, using 10–20 % start volume and opt-in rules for driver, registry and service changes;
- numeric generic pass criteria (≤ 1 underrun per endpoint per 5 min, clean exit within 5 s, handles ±5 %);
- added the HW-POC, HW-CAP, HW-SYNC, HW-ID, HW-LC and HW-PERF rows, plus HW-BT-12…15 and HW-MIX-11;
- a Phase column that resolves the PoC scope conflicts (hot-add, live volume, re-acquisition);
- Info-only rows;
- a traceability table.

Not scheduled: E-FB-2 and E-FB-5 listening experiments, which need a limiter (Phase 04, opt-in).

## 9. Verification performed (automated / desk only)
| Check | Method | Result |
|---|---|---|
| Phase 00 commit | `git log` | `07ad667 chore(repo): initialize Sonicast project` |
| Parent repo untouched | `git -C <user-profile> status -- Documents/Projects/sonicast` | only `?? Documents/Projects/sonicast/` (unchanged) |
| Sensitive data scan | regex for user names, local paths, MAC/BT addresses, endpoint IDs in `docs/` | PASS (no hits after fixes) |
| Research deliverables | file listing | 16/16 research files + 2 phase files |

Hardware verification: **none performed**. All hardware tests are `PENDING`.

## 10. Known limitations
- All Bluetooth multi-sink conclusions are experiment-gated (X-2).
- Some citations are secondary or community sources, and are labelled as such: piconet limit, EBU R37, MMCSS thread limit, some vendor latency claims.
- Process-loopback EXCLUDE scope is not explicitly documented (X-1).
