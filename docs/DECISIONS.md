# Architecture & Process Decision Log

Format: ID · date · status (`Accepted`, `Proposed`, `Superseded`) · context · decision · alternatives · justification.

---

## D-003 · 2026-12-12 · Accepted — Dedicated Git repository for the project
- **Context:** The parent user-profile directory (`%USERPROFILE%`) is itself a Git repository; `sonicast/` was an untracked folder inside it.
- **Decision:** `git init -b main` inside `sonicast/`. No remote created.
- **Justification:** Isolates project history, avoids accidental commits into the home-directory repository.

---

# Phase 01 technical decisions

Status vocabulary: **Accepted** (validated by documentation; low hardware risk), **Provisional** (depends on Phase 02+ hardware experiments), **Deferred**.
Evidence: `docs/research/*.md` (cited by file name). Experiment IDs (E-…, Q…, V…, U…) are defined in those files.

## D-007 · Superseded for Core by D-033 — Target framework `net10.0-windows`
- **Context:** O-001. .NET 10 is LTS (released 2025-11-11, support to 2028-11-14); .NET 11 is STS; .NET 9 reached end of support 2026-11-10 (LIBRARY-EVALUATION).
- **Options:** `net10.0-windows`; `net10.0-windows10.0.19041.0`; `net11.0-windows`.
- **Selected:** `net10.0-windows` (no OS-version suffix). Process loopback is plain COM interop and is guarded at runtime with `OperatingSystem.IsWindowsVersionAtLeast(...)`.
- **Justification:** LTS; the OS-versioned TFM would pull the Windows SDK projection package for no benefit.
- **Trade-offs / risks:** none significant. **Validation:** E-LIB-1 (first build in Phase 02).

## D-008 · Accepted, resolved by D-026 — Development SDK and `global.json`
- **Context:** Installed SDKs are 9.0.200 (end of support) and 11.0.100. SDK 11 is documented to support targeting `net10.0` (an SDK supports TFMs up to its own runtime); 10.0.15 targeting packs are installed locally. No build has been run yet.
- **Options:** (A) keep SDK 11 + `global.json` `{"sdk":{"version":"11.0.100","rollForward":"latestFeature"}}`; (B) install .NET 10 SDK (`winget install Microsoft.DotNet.SDK.10`, manual) + `global.json` `{"sdk":{"version":"10.0.100","rollForward":"latestFeature"}}`.
- **Selected:** (B) is preferred (SDK = TFM = LTS, mirrors CI). (A) is the acceptable interim if the user does not install SDK 10.
- **Risks:** committing (B) before SDK 10 is installed breaks every `dotnet` command. **Validation:** `dotnet --list-sdks`, then E-LIB-1. `global.json` is created in Phase 02, not now.

## D-009 · Provisional — Capture mechanism
- **Context:** O-002 (AUDIO-CAPTURE).
- **Options:** process loopback INCLUDE/EXCLUDE; endpoint loopback; Stereo Mix; virtual audio driver; own driver.
- **Selected:** **Primary:** process loopback with `PROCESS_LOOPBACK_MODE_EXCLUDE_TARGET_PROCESS_TREE` on Sonicast's own PID. **Fallback 1:** WASAPI endpoint loopback of one user-chosen source endpoint that is never a render target. **Fallback 2 (optional, user-installed only):** a third-party virtual cable as the source endpoint. Rejected: Stereo Mix (driver-dependent, often absent), own kernel driver (unjustified).
- **Justification:** EXCLUDE(self) makes recursive capture impossible by construction and needs no driver.
- **Risks:** the scope of EXCLUDE capture (all endpoints vs default endpoint only) is not explicitly documented (≈75 % confidence it is all endpoints); exclusive-mode and protected (DRM) streams are not capturable by any user-mode method; endpoint loopback delivers no packets during silence.
- **Validation:** E-CAP-1 (scope), E-FB-1, E-FB-3, E-CAP-7 in Phase 02.

## D-010 · Provisional — Feedback prevention and the "native endpoint"
- **Context:** O-005 (FEEDBACK-PREVENTION). Even with EXCLUDE(self), applications keep playing natively on their own endpoint; rendering the captured mix there again doubles audio, and that native copy cannot be delayed.
- **Selected:** routing rules enforced in code (R1–R10 in FEEDBACK-PREVENTION): never render into an endpoint being endpoint-loopback-captured (exact-ID hard block, R1); under process loopback, the **native** endpoint — PoC definition: the Windows default render endpoint for the Console/Multimedia role only — is excluded from targets unless the user explicitly opts in (`--allow-native`, accepting audible doubling); if a running target *becomes* the default (default-device change), its pipeline is **muted and reported** (state `Native`) until the user restarts with `--allow-native` or changes the default back; Sonicast never creates `Communications`-category streams; capture source and targets are validated on every start and on every default-device change.
- **Trade-offs:** the default output device usually cannot be a synchronized Sonicast target. Recommended user setup: set the Windows default output to an endpoint nobody listens to (or that is one of the listened devices, accepting it as the uncontrollable "native" reference).
- **Validation:** E-FB-1…E-FB-5, HW-FN-07, HW-FN-08.

## D-011 · Accepted for Phase 02 — Audio library: NAudio (hybrid)
- **Context:** O-003 (LIBRARY-EVALUATION).
- **Options:** NAudio; direct COM interop (hand-written / CsWin32); CSCore (unmaintained); WinRT AudioGraph (no per-process loopback, less control).
- **Selected:** `NAudio.Core` + `NAudio.Wasapi` **3.3.0** (MIT, published 2026-10-19), pinned exactly, used only behind Sonicast interfaces (`IEndpointCatalog`, `ICaptureSource`, `IRenderSink`); direct COM interop for gaps (e.g. `IAudioClockAdjustment`, extra property keys). Do not reference the `NAudio` meta-package.
- **Risks:** rapid 3.x release cadence (API churn); package ships a `net9.0` asset (consumable from `net10.0`). **Validation:** Phase 02 exit review; replace pieces that fail experiments.

## D-012 · Accepted — Endpoint abstraction
- **Context:** ENDPOINT-ABSTRACTION. Physical devices do not map 1:1 to endpoints (splitters → 1 endpoint; a headset → A2DP+HFP endpoints sharing a ContainerId; the same headset may appear under different endpoint IDs through different driver paths, e.g. Intel SST offload).
- **Selected:** the routable unit is a **render endpoint ID** (MMDevice ID). Model fields are split into OS-provided (ID, friendly name, state, form factor, mix format, ContainerId, `PKEY_AudioEndpoint_StableId` when present), inferred (transport, category — optional, may be `Unknown`), and runtime (latency estimates/measurements, buffer, session, sync, error). Unknown endpoints remain routable. ContainerId groups endpoints of one physical device, except the machine-wide built-in container. An "endpoint + channel set" target is a future extension (D-019).
- **Risks:** endpoint IDs change on driver update/reinstall. **Validation:** E-EP-* experiments (reconnect, port change, driver update).

## D-013 · Accepted — No fixed endpoint count
- **Selected:** all collections of targets are dynamic; capacity is discovered at runtime (open succeeded, glitch counters) and reported per endpoint. No constant caps anywhere in code or UI. Practical limits (Bluetooth airtime, USB bandwidth, CPU) are reported, not pre-imposed.

## D-014 · Accepted (design), Provisional (parameters) — Fan-out and buffer architecture
- **Context:** MULTI-DEVICE-RENDERING, PERFORMANCE-AND-SCALABILITY.
- **Options:** per-endpoint copied queues; ref-counted blocks; single broadcast ring with per-reader cursors; lock-free vs locked.
- **Selected:** one preallocated **single-writer broadcast ring** of canonical float32 frames with timestamps; each endpoint pipeline owns a read cursor; slow readers are overrun (**drop-oldest per endpoint**, counted), the writer never blocks. Zero allocations on audio threads.
- **Trade-offs:** ring size bounds the maximum delay compensation (size it from the largest expected delay, e.g. seconds, not milliseconds). **Validation:** unit tests with fake readers; SIM-01/02.

## D-015 · Provisional — Independent render pipelines
- **Selected:** one event-driven shared-mode WASAPI render client per endpoint on its own thread (MMCSS task "Audio" by default, "Pro Audio" optional), each with its own health state machine and watchdog; one endpoint's failure never stops capture or other endpoints (DEVICE-LIFECYCLE recovery state machine).
- **Risks:** event signalling on Bluetooth/SST endpoints (E-MD-6); thread count grows with N. MMCSS has a reported default cap of 32 registered threads (secondary source, PERFORMANCE-AND-SCALABILITY) — **MMCSS registration failure is non-fatal**: the pipeline runs at normal priority and the condition is reported. Fake-sink tests (N up to 64) do not register MMCSS. **Validation:** E-MD-1, E-MD-3, E-MD-6, SIM-01.

## D-016 · Provisional — Format conversion and drift-correction actuator (resolves O-004)
- **Context:** Workstream B proposed Windows conversion (`AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | SRC_DEFAULT_QUALITY`) plus `IAudioClockAdjustment`/RATEADJUST for drift; Workstream C proposed an own variable-ratio resampler. Both are undocumented/untested for this use.
- **Selected:** **Phase 02:** canonical stream = float32 stereo at a **requested 48 kHz** (process-loopback clients have no usable `GetMixFormat`; NAudio defaults to 44.1 kHz, which would cause double resampling on 48 kHz endpoints); the accepted format is recorded (E-CAP-3), endpoint-loopback fallback uses the endpoint mix format; Sonicast does channel mapping (stereo → endpoint layout) and gain; Windows does rate/format conversion via `AUTOCONVERTPCM | SRC_DEFAULT_QUALITY`; no drift correction, but drift is **measured** and logged. **Phase 04:** choose the drift actuator by experiment — RATEADJUST (E-MD-2, Q3) vs own resampler (PI/DLL-controlled, Adriaensen pattern). Own resampler is the fallback if RATEADJUST range/quality is inadequate or incompatible with AUTOCONVERTPCM.
- **Justification:** keeps the PoC minimal and makes the Phase 04 choice evidence-based.

## D-017 · Provisional — Synchronization strategy
- **Context:** SYNCHRONIZATION. Software timestamps (`IAudioClock::GetPosition` + QPC) are not acoustic time; Bluetooth codec/air/headset delay is invisible to Windows APIs (no documented delay-report exposure).
- **Selected:** MVP (Phase 04): shared QPC timeline; **delay faster endpoints to the slowest** via ring-cursor lag; per-endpoint manual offset with a click test signal; latency policy (sync all / lowest latency / leave slow endpoint unaligned); drift correction per D-016. Later: automatic microphone calibration (sweep/MLS + cross-correlation), re-sync after reconnects. Every number labelled measured vs estimated.
- **Trade-offs:** total latency = slowest endpoint (often Bluetooth). The native endpoint (D-010) cannot be delayed.
- **Validation:** Q1–Q6, HW-MIX-01…05 with acoustic measurement.

## D-018 · Provisional — Bluetooth support boundaries
- **Context:** BLUETOOTH-SCALABILITY. One Bluetooth radio per Windows stack (documented); Classic piconet ≤ 7 active links (secondary sources); multi-sink A2DP on Windows 11 neither documented nor denied; airtime marginal at 4–5 SBC-HQ streams (inference); HFP switch triggered by mic or Communications streams (documented).
- **Selected:** Sonicast treats every Bluetooth endpoint Windows exposes as an ordinary endpoint. Public claims: none until verified. Targets: **2 Classic headphones = baseline validation target**, 3 = stretch, 4–5 = extended experiment; recommend USB Bluetooth transmitter dongles (each a USB audio endpoint) for larger groups. Never trigger HFP. Multiple internal/USB Bluetooth radios are not a supported scaling path.
- **Validation:** E1, E2, E3 (SST offload), E5, E6, HW-BT-*.

## D-019 · Accepted — Multi-AUX support boundaries
- **Selected:** passive splitters / distribution amplifiers are **one endpoint** and are presented as such (no fake per-headphone control). Independent analog outputs require separately exposed endpoints (USB sound cards/DACs, interfaces, driver-exposed jacks). Channel-pair routing inside one multichannel endpoint ("endpoint + channel set") is **deferred** beyond the MVP.

## D-020 · Accepted — USB expansion as the recommended scaling path
- **Selected:** USB Audio Class devices (inbox UAC1/UAC2 drivers), including USB Bluetooth transmitters, are the documented-driver path to more independent outputs. Limits (isochronous bandwidth, hub power, controller limits) are hardware-dependent and reported at runtime.

## D-021 · Accepted — No own virtual audio device
- **Selected:** Sonicast ships no driver and creates no virtual endpoint. A user-installed third-party virtual cable may be selected as a capture source (fallback 2, D-009). Revisit only if E-CAP experiments show user-mode capture is insufficient.

## D-022 · Deferred — LE Audio and Auracast
- **Context:** Windows 11 LE Audio needs OEM drivers; Microsoft "Shared audio" broadcasts to two LE Audio accessories on select PCs and disables other Bluetooth endpoints while active; no general app-level Auracast source API is documented.
- **Selected:** no special integration. LE Audio and Shared-audio endpoints are handled as ordinary endpoints. Revisit when a public API exists.

## D-023 · Superseded by D-034 — Desktop UI technology
- **Selected:** WPF + MVVM (CommunityToolkit.Mvvm) for Phase 05; WinUI 3 rejected for now (packaging/runtime overhead), WinForms rejected (UX). Re-validate at Phase 05 start.

## D-024 · Accepted — Test framework
- **Selected:** xUnit v3 (`xunit.v3`, Apache-2.0; 4.0.4 verified 2026-12-04 on nuget.org — re-verify at Phase 02 start).

## D-025 · Accepted — MIT license
- **Context:** application packages include NAudio, Avalonia, CommunityToolkit.Mvvm and the .NET runtime (MIT), and Skia and ANGLE (BSD 3-Clause).
- **Selected:** MIT, chosen by the maintainer on 2026-12-13. Rule unchanged: no GPL/LGPL or non-OSI dependencies without a new decision. Shipped notices are in `THIRD-PARTY-NOTICES.md`.

---

# Phase 02 decisions

## D-026 · 2026-12-12 · Accepted — SDK pin (resolves D-008)
- **Context:** .NET SDK 10.0.405 is now installed (with 9.0.200 and 11.0.100).
- **Decision:** `global.json` pins `10.0.405` with `rollForward: latestPatch` (SDK = TFM = LTS, D-008 option B). `net10.0-windows` builds cleanly (X-3 closed).

## D-027 · 2026-12-12 · Accepted — Test runner: xUnit v3 on Microsoft.Testing.Platform
- **Context:** `xunit.v3` 4.0.4 uses Microsoft.Testing.Platform (MTP); on the .NET 10 SDK, `dotnet test` in VSTest mode fails with "Testing with VSTest target is no longer supported".
- **Decision:** `global.json` sets `"test": { "runner": "Microsoft.Testing.Platform" }`. Only `xunit.v3` 4.0.4 is referenced; `Microsoft.NET.Test.Sdk` and `xunit.runner.visualstudio` from the plan are **not** used (fewer dependencies).
- **Consequences:** commands use `dotnet test --solution Sonicast.slnx` for the solution and `dotnet test --project <path>` for one test project. Trait filters are `--filter-trait "Category=Hardware"` / `--filter-not-trait "Category=Hardware"`.

## D-028 · 2026-12-12 · Accepted — NAudio 3.3.0 API usage (confirms D-011)
- **Verified:** NAudio.Core/NAudio.Wasapi 3.3.0 are still the latest stable (MIT, published 2026-10-19; a `22.0.0` NAudio.Wasapi entry is unlisted and ignored). APIs were read from the shipped assemblies and XML docs, not assumed.
- **Used:** `MMDeviceEnumerator` (enumeration, defaults, notification client), `AudioClient` (`Initialize`, `SetEventHandle`, `IsFormatSupported`, `ActivateProcessLoopbackAsync(pid, ProcessLoopbackMode.ExcludeTargetProcessTree)`), struct buffer leases for render/capture (`GetBufferLease`), `AudioClockClient`.
- **Not used:** `WasapiOut`, `WasapiCapture`, `WasapiLoopbackCapture` (event/byte[]-per-packet model; Sonicast owns its threads).
- **Pitfall found in review (C1):** `RenderBufferLease.Dispose` releases **zero** frames unless `Release(frames)` is called; Sonicast calls it explicitly, guarded by a hardware regression test.
- **Interop:** only `avrt.dll` (MMCSS) via `[DllImport]`; `[LibraryImport]` needs `AllowUnsafeBlocks`, which stays off.

## D-029 · 2026-12-12 · Accepted — Phase work branch, single checkpoint commit
- **Decision:** Work happens on the local branch `phase-02-wip` (WIP commits); the phase is delivered to `main` as one squashed commit `feat(audio): implement multi-endpoint audio proof of concept`. Commits use the `type(scope): subject` format.

## D-030 · 2026-12-12 · Accepted — CLI syntax (refines PHASE-02-PLAN §5)
- `--source` is **required** (no implicit capture/playback). `--targets` takes any number of values, space- and/or comma-separated.
- Endpoint references: exact ID, 1-based index of the active list (`2` or `#2`), or a unique short-ID prefix (≥ 4 hex chars). Friendly names are never used.
- `inspect <e>` or `inspect --endpoint <e>`; `diagnose [--json] [--capture-seconds <s>]` (render probes initialize only, never start).
- Tone: default 440 Hz, amplitude 0.1 (−20 dBFS), hard maximum 0.5; default duration 10 s. Capture sources run until Ctrl+C unless `--duration`.
- Added exit code 5 (another instance running, R7) and 10 (internal error). `--offset` is deferred to Phase 04 (synchronization).

## D-031 · 2026-12-12 · Accepted — Broadcast ring policies (implements D-014)
- One preallocated float32 ring (default 2 s), single writer, unlimited readers. Writer: reserve (full fence) → copy → publish (release). Reader: acquire → copy → full fence → validate against the reservation; a torn copy becomes silence + overrun resync.
- **Priming:** a reader outputs silence until `target` frames are buffered, then starts at `written − target`. **Underrun:** deliver what exists, zero-fill, count once per episode, re-prime. **Overrun:** a reader lagging more than `capacity − capacity/8` jumps to `written − target`; skipped frames are counted as dropped. The writer never waits.
- **Per-pipeline target:** `max(--latency-ms, device buffer + 30 ms)`, capped at `capacity − capacity/8` (review M4).

## D-032 · 2026-12-12 · Accepted — Runtime feedback rules (implements D-010 / R1, R5, R7, R8, R9)
- R1 is enforced twice: by `RoutingValidator` before start and by the engine at pipeline start (from `EngineOptions.CapturedEndpointId` and from the endpoint-loopback source itself). No option overrides it.
- R5: after every default-device notification and once right after start, the CLI re-reads the Console **and** Multimedia defaults on the control thread and mutes (silence, reader keeps advancing) any process-mode target that became native; unmutes when it no longer is. If the default query fails, the current mute state is kept (never unmute on error). Windows settings are never changed.
- R7: named mutex `Local\Sonicast.Engine.v1` for `start` and `diagnose`.
- R9 (deviation): output is hard-clamped at 0 dBFS in `ChannelMapper`; the optional −1 dBFS soft ceiling/limiter is deferred.

---

# Phase 02B decisions

## D-033 · Accepted — Portable Core and Windows audio backend

- **Decision:** target `net10.0` for Core and its tests. Keep the WASAPI backend, Windows CLI, and Windows tests on `net10.0-windows`. The backend references Core and owns Windows endpoint metadata, notifications, native interop and diagnostics. The CLI composes the backend. Core has no dependency on Windows audio or NAudio.
- **Contracts:** retain existing contracts in Core. Use source endpoint identity for the engine's R1 check and let the sink prepare its render thread and clean up thread-local resources on stop. Backends supply native-output flags and grouping data; Windows roles and interpretation stay in the Windows backend. Keep NAudio.Core and NAudio.Wasapi pinned to 3.3.0 in the backend.
- **Verification:** run portable xUnit on hosted Windows, Linux, and macOS. Run deterministic Windows backend and CLI tests only on Windows. Run hardware-trait cases locally on a suitable Windows host. See the [Phase 02B report](phases/PHASE-02B.md) for execution results.

## D-034 · Accepted — Avalonia desktop UI and platform roadmap

- **Decision:** use Avalonia with MVVM in Phase 05, superseding the WPF choice in D-023. Keep the engine independent of UI types. Plan PipeWire for Linux and Core Audio for macOS. Plan self-contained, platform-specific application distribution.
- **Scope:** Phase 02B implements the Core boundary and Windows backend. The UI, additional backends, and distribution work have their own [roadmap stages](ROADMAP.md).

## D-035 · Accepted — Mirror Mode and Managed Mode boundary

- **Decision:** Mirror Mode retains native application playback while rendering eligible captured audio through independent Sonicast pipelines. Retain D-032 safety rules and the Windows `--allow-native` warning.
- **Future Managed Mode:** require explicit opt-in, a verified isolated input, and ownership of all selected audible pipelines. Platform-specific routing, permission handling, and restoration belong to the backend. Virtual endpoints and driver requirements are separate platform decisions. [Architecture](ARCHITECTURE.md#future-managed-mode)

---

## Open questions carried into Phase 02 (experiment-gated)
Status after Phase 02 is in [phases/PHASE-02.md](phases/PHASE-02.md#technical-risks-x-1x-5).

| ID | Question | Resolved by |
|---|---|---|
| X-1 | Process-loopback EXCLUDE scope: all endpoints or default only? | E-CAP-1 |
| X-2 | Can Windows 11 stream A2DP to ≥ 2 Classic sinks concurrently on this machine (Intel SST offload)? | E1, E3, HW-BT-02 |
| X-3 | Does SDK 11 build `net10.0-windows` cleanly (if SDK 10 not installed)? | **Closed (Phase 02):** SDK 10.0.405 installed and used (D-026) |
| X-4 | Is loopback capture pre- or post-endpoint volume/mute? | E-CAP-5 (SYNCHRONIZATION Q6) |
| X-5 | Does RATEADJUST work with AUTOCONVERTPCM, and over what range? | E-MD-2, Q3 (Phase 04) |

## D-036 · 2026-12-12 · Accepted — Protect sample peaks without adding audio delay

Silence non-finite input before gain/mixing, accumulate stereo downmix safely, and impose a −1 dBFS sample peak in the production pipeline. Preserve ordinary unity-gain samples below the ceiling. The ceiling can distort sustained overload; it does not meter intersample peaks. Preserve WASAPI conversion, do not add a generic SRC until a backend requires it, and leave adaptive resampling for Phase 04. [Phase 03 rationale](phases/PHASE-03.md#audio-contract-and-choices)

## D-037 · 2026-12-12 · Accepted — Single-owner lifecycle and software timing observations

A session starts once, cleans up partial startup, and contains endpoint and teardown faults separately. A watchdog tracks render progress, and native resources outliving a join deadline are not disposed underneath a live thread. Publish last capture position and host timestamp without tagging individual frames. Keep backend render clock observations separate from acoustic time, and take process metrics only on the control thread. [Phase 03 diagnostics](phases/PHASE-03.md#diagnostics-and-synchronization-preparation)

## D-038 · 2026-12-12 · Accepted — Control queue fill, observe device clocks separately

Use opt-in per-output slew-limited PI and cubic fractional ring reads. Preserve the integer legacy path. The portable actuator consumes source frames against each independently paced render callback, while a robust clock observer reports drift and observation age. No background clock or unbounded queue is introduced. This correction is not a general-purpose SRC or acoustic proof. [Research and limits](phases/PHASE-04.md#research-and-choices)

## D-039 · 2026-12-12 · Accepted — Manual local calibration without changing system routing

Keep manual, nonnegative per-output delay profiles local, validate the endpoint/format/configuration and expose uncertainty. Treat queue-size compensation as a fallback estimate. Preserve native Mirror Mode playback and never present it as controlled. Defer automatic mic measurement, driver installation and Managed Mode routing until separately authorized and validated. [Feasibility](phases/PHASE-04.md#mirror-mode-and-managed-mode-feasibility)

## D-040 · 2026-12-12 · Accepted — Size the ring for the synchronized worst case

One overrun threshold (`BroadcastRing.OverrunThresholdFrames`) is used for admission, controller targets and reads. Before start the engine sizes the ring for the largest admissible lag: max(target, 230 ms) + up to 1000 ms alignment/manual delay + 200 ms device buffer + 30 ms margin, capped at 60 s. An endpoint that still cannot fit is rejected before it opens a stream, so a reader never loops through overruns at runtime. Supersedes the "reject rather than grow" rule in D-039. [Phase 04](phases/PHASE-04.md#engine-delay-and-diagnostics)

## D-041 · 2026-12-12 · Accepted — Look-ahead sample-peak limiter before the hard ceiling

Replace the bare −1 dBFS clip as the primary ceiling with a channel-linked limiter: 1 ms fixed look-ahead (the same on every endpoint, so it does not change alignment), linear attack, 100 ms release, bit-exact below the ceiling. The hard clamp stays as a safety net. It limits sample peaks only, not true peaks. Supersedes the "no look-ahead" part of D-036.

## D-042 · 2026-12-12 · Accepted — Synchronization modes

`--mode synchronized` (default with `--sync`): align every managed endpoint to the slowest known presentation. `low-latency`: request the smallest safe shared-mode engine period (IAudioClient3, at least 3 ms) per endpoint, with fallback to the regular path, and a target of the largest device buffer + 20 ms; automatic alignment is capped at 20 ms. `video`: as synchronized, plus an advisory audio/video offset for a media player. Exclusive mode is not used. [Low-latency research](research/LOW-LATENCY-WASAPI.md)

## D-043 · 2026-12-12 · Accepted — Alignment combines automatic, calibrated and manual terms

Per endpoint: automatic offset = slowest known presentation − own (device buffer + OS stream latency + stored output latency), capped at 1000 ms; manual delay adds on top; the minimum is subtracted so the earliest endpoint gets zero. A manual delay on one endpoint no longer disables automatic alignment of the others.

## D-044 · 2026-12-12 · Accepted — Latency stages carry evidence labels

Each endpoint reports ring, resampler, limiter, sync offset, device buffer, OS stream, transport and acoustic stages labelled Measured, Estimated, Calibrated or Unobservable. A stored output latency is Calibrated only when the profile marks it as physically measured; user estimates stay Estimated. The A/V offset is never Measured. Zero latency is not claimed anywhere.

## D-045 · 2026-12-12 · Accepted — Driverless Managed Mode through an isolated source endpoint

Managed Mode uses only documented APIs: the user routes the chosen applications (or the default output) to an endpoint they do not listen to and mutes it; Sonicast captures that endpoint (endpoint loopback) or one application tree (process loopback INCLUDE, `--source app:`) and renders every audible copy itself. The undocumented per-app routing interface and an own virtual audio driver are not used; a driver needs separate approval. Whether the capture is pre- or post-mute/volume on a given device is a physical test (TESTING Test M). [Managed Mode research](research/MANAGED-MODE.md)

## D-046 · 2026-12-12 · Accepted — A/V sync is an advisory offset

Players compensate only for the latency of their own output. Sonicast cannot delay video, so in `video` mode it prints the presentation latency of the slowest managed endpoint for the user to apply in a player (mpv `--audio-delay`, negative value delays the video). Browser A/V correction would need a separate extension and is not built. [A/V research](research/AV-SYNC.md)

## D-047 · 2026-12-12 · Accepted — Filter capture and render timelines before control

The controller input is the filtered capture position at the de-jittered render request time, not the raw publication staircase at the render thread's wake time. Both timelines go through a second-order delay-locked loop over (frames, host time): 2 Hz at start, 0.1 Hz after 4 s, error limited to three times its running mean (at least 0.5 ms), restart on an error or observation gap above 40 ms (below the 50 ms freshness limit). The packet estimate remains the fallback before the loop settles. Generated sources are paced in fixed 10 ms blocks; on Windows with a high-resolution waitable timer, without changing the system timer resolution. Lock thresholds are unchanged. Measured cause and effect: [Phase 04](phases/PHASE-04.md#software-lock-on-real-devices-follow-up).

## D-048 · 2026-12-12 · Accepted — Avalonia desktop host and shared Windows session ownership

Pin Avalonia.Desktop and Avalonia.Themes.Fluent to 12.2.1 and CommunityToolkit.Mvvm to 8.4.2 for the Windows .NET 10 desktop project. Keep all UI package references out of Core and the CLI. A Windows desktop control thread owns the engine and shares the existing named engine mutex and calibration store with the CLI. A separate desktop mutex handles duplicate launches. Use atomic per-user JSON for desktop preferences and continue reading the existing calibration file schema. [Avalonia Desktop](https://www.nuget.org/packages/Avalonia.Desktop/12.2.1) · [Avalonia Fluent](https://www.nuget.org/packages/Avalonia.Themes.Fluent/12.2.1) · [CommunityToolkit.Mvvm](https://www.nuget.org/packages/CommunityToolkit.Mvvm/8.4.2)

## D-049 · 2026-12-12 · Accepted — Independent output recovery and Windows power notifications

Keep capture and timing on one generation during output changes. Add and retire pipelines on the existing control thread. Drive topology from Windows endpoint events, refresh the endpoint fingerprint before reopening, and use bounded deadlines for transient failures. Suspend and resume use the Windows power notification callback through the backend. Only capture failure or system power transitions require replacing the capture generation. No new packages are required. [Windows device notifications](https://learn.microsoft.com/en-us/windows/win32/api/mmdeviceapi/nn-mmdeviceapi-immnotificationclient) · [Windows power registration](https://learn.microsoft.com/en-us/windows/win32/api/powerbase/nf-powerbase-powerregistersuspendresumenotification)

## D-050 · 2026-12-13 · Accepted — Single-screen desktop with Windows endpoint volume

The desktop centres on source, devices and one Start/Stop control; technical controls move to Settings > Advanced and no engine function is removed. Switching a device on while stopped still starts casting to it. The device slider controls the Windows endpoint volume and mute so that changes in Sonicast, the Windows mixer and supported hardware controls stay in step; echoes of Sonicast's own writes are suppressed by event context. The Sonicast per-device level and master level remain software gains. Devices without an endpoint volume fall back to the Sonicast level. Device meters use the endpoint peak meter and run only during a session. Interface controls use custom Avalonia control themes; no new packages are required. [IAudioEndpointVolume](https://learn.microsoft.com/en-us/windows/win32/api/endpointvolume/nn-endpointvolume-iaudioendpointvolume) · [IAudioMeterInformation](https://learn.microsoft.com/en-us/windows/win32/api/endpointvolume/nn-endpointvolume-iaudiometerinformation)

## D-051 · 2026-12-13 · Accepted — Windows-first public Beta

The Windows build is released as a public Beta before Linux and macOS work starts. Windows is the only backend with implementation, device-lifecycle handling and physical validation; holding it for other platforms would delay feedback on the core promise without reducing risk. Linux (PipeWire) and macOS (Core Audio) follow on the same portable Core, and a stable cross-platform release comes after their validation. Phase 08 packages the Windows Beta; it does not start without approval. Physical checks that remain pending are listed in the Beta release notes rather than reported as passed. Precompiled (ReadyToRun) output is used for runtime-specific publish because it reached the first window in about half the time of the JIT build in measured launches. [Phase 07](phases/PHASE-07.md)

## D-052 · 2026-12-13 · Accepted — Per-user Inno Setup installer and self-contained folder publish

The Windows Beta ships as a per-user Inno Setup installer and a portable ZIP, both from one self-contained win-x64 ReadyToRun publish. Per-user installation needs no administrator rights. The application is published as a folder without trimming or single-file bundling: trimming is unsafe for the reflection and COM interop the UI and audio libraries use, and single-file native extraction adds a startup step and antivirus friction for no user benefit. Release publish omits debug symbols because the XAML compiler records local source paths in them; package PDB and XML documentation files are removed. Inno Setup 6.7.4 is a build tool pinned by SHA-256, not a runtime dependency. MSIX was not selected because it requires a signing certificate to install outside the Store. Builds are unsigned until a certificate exists, which the user documentation states. Version tags create a draft pre-release only; publishing stays manual. [Phase 08](phases/PHASE-08.md) · [Inno Setup](https://jrsoftware.org/isinfo.php)

## D-053 · 2026-12-13 · Accepted — First public release is 0.1.0

The maintainer publishes the Windows build as `0.1.0`, a regular release, instead of `0.1.0-beta.1`. This replaces the Beta label in D-051; the Windows-first order is unchanged. Unverified hardware cases stay listed under known limitations in the release notes. [Phase 08](phases/PHASE-08.md)
