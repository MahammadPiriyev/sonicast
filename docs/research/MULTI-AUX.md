# MULTI-AUX — Multiple analog (3.5 mm / line) outputs

Status: Phase 01 research (Workstream A). No hardware experiments exist; nothing is physically verified. Labels: **[DOC]** documented, **[PROPOSAL]** architectural proposal, **[HYP]** engineering hypothesis, **[COMM]** community report, **[UNVERIFIED]** no authoritative source found, **[INF]** inference (physics/engineering reasoning, no source).

## 1. Scope
How several analog headphone/speaker outputs map to Windows endpoints: Case A (several headphones on one endpoint via splitter / distribution amp), Case B (several independently addressable analog endpoints, e.g. multiple USB sound cards), Case C (channel pairs of one multichannel interface mapped to separate physical outputs, plus Realtek front/rear jack retasking and multistream). Reference machine: a laptop with **one** 3.5 mm jack. Endpoint model: WINDOWS-AUDIO.md; USB specifics: USB-AND-MIXED-DEVICES.md; matrix: MULTI-DEVICE-COMPATIBILITY.md.

## 2. Key findings
- **Windows addresses endpoints, not connectors.** Number of independently controllable outputs = number of endpoints the driver topology yields, not the number of jacks (WINDOWS-AUDIO.md, Audio Endpoint Builder doc).
- **Case A is one endpoint.** A passive splitter or headphone distribution amp is invisible to Windows: all headphones share signal, volume, latency. Class: NOT INDEPENDENTLY ADDRESSABLE. Sonicast treats it as a single output.
- **Case B is the clean solution for independent analog outputs:** each USB sound card/DAC enumerates as its own endpoint with its own clock, volume, buffer. A one-jack laptop therefore needs additional hardware for any second independent analog output. Class for 2-3 analog outputs on the reference laptop: REQUIRES ADDITIONAL HARDWARE.
- **Case C needs a new abstraction (endpoint + channel set):** a multichannel device may appear as one multichannel endpoint; Sonicast would render a multi-channel stream with per-pair gains. Shared mode is limited to 8 channels for the inbox UAC2 driver [DOC]. Many drivers may expose separate stereo endpoints per pair instead [COMM/UNVERIFIED]; both must work.
- **Front/rear panel & Realtek multistream are driver- and board-dependent.** Realtek offers an optional two-independent-streams mode; users frequently report mirroring [COMM]. Not available on the reference laptop (single combo jack, unverified). Microsoft documents a topology (one host pin -> two bridge pins) in which endpoints exist but are mutually exclusive — exactly the failure mode to detect.
- **Electrical loading (Case A):** paralleling headphones lowers load impedance (N identical headphones in parallel = Z/N); a weak laptop headphone amp may distort or limit volume [INF]. A powered distribution amp isolates loads.

## 3. Detailed findings

### 3.1 Case A — one endpoint, several headphones
- **[DOC]** Core principle: Windows sees only what the driver exposes at a bridge pin; passive splitters have no PnP presence. Jack-presence detection only reports plug/unplug of the (first) connector (Audio Endpoint Devices, Learn, 2025-04-15: https://learn.microsoft.com/en-us/windows/win32/coreaudio/audio-endpoint-devices ). Plugging a Y-splitter into one jack = one "Headphones" endpoint.
- Passive Y splitter [INF]: same stereo signal to each; load impedances in parallel (two 32 ohm -> 16 ohm; four -> 8 ohm); output voltage constant but current doubles, reducing headroom on low-power outputs; crosstalk/ground-loop issues possible; mixing high- and low-impedance headphones gives unequal loudness; no per-headphone volume. Source for specific values: none (Ohm's law reasoning). Confidence medium.
- Powered distribution amp (4-8 outputs, per-output pots) [INF]: buffers each output, individual analog volume knobs, one Windows endpoint; works from the laptop jack or from a USB DAC. Cost/availability: not researched (hardware retail); no software control. Sonicast cannot sync or delay-align different headphones on the same amp (they are in perfect sync, which is a benefit).
- Sonicast implication [PROPOSAL]: show as one device; offer a documented "multiple listeners on one output" tip; no special code.

### 3.2 Case B — multiple independent analog endpoints
- Each USB audio device -> its own endpoint(s): UAC1 via `usbaudio.sys` (https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/usb-audio-class-system-driver--usbaudio-sys- , updated 2025-07-18); UAC2 via `usbaudio2.sys` inbox since Windows 10 1703 (https://learn.microsoft.com/windows-hardware/drivers/audio/usb-2-0-audio-drivers , 2025-10-29). [DOC] Both are "no vendor driver needed".
- **Independent render/volume:** [DOC] shared-mode streams are per endpoint; session volume and endpoint volume are per endpoint (Exclusive-Mode Streams page, Learn, 2026-07-17, https://learn.microsoft.com/en-us/windows/win32/coreaudio/exclusive-mode-streams ). Hardware volume of cheap USB cards is exposed through the UAC Feature Unit (inbox UAC2 supports mute/volume GET/SET, one volume range only). Software volume in Sonicast is always available as a fallback [PROPOSAL].
- **Independent clocks:** each USB card has its own oscillator (asynchronous USB audio) [DOC: sync types listed in the UAC2 driver page: async, sync, adaptive] -> long-term drift between outputs unless resampled (SYNCHRONIZATION.md).
- **Latency/buffering:** [DOC] USB audio relies on system software to move data (no direct DMA); the engine uses event signalling tied to IRP completion for USB devices (Exclusive-Mode Streams). Typical WASAPI shared latencies per device: UNKNOWN, measure.
- **Identity:** identical sound cards share name/VID/PID; endpoint IDs persist [DOC], but whether they remain tied to the same physical port when no serial number is present [UNVERIFIED]. Mitigation: show disambiguation, allow rename, rebind on re-plug via user confirmation (DEVICE-LIFECYCLE).
- **USB bandwidth and power** (details in USB-AND-MIXED-DEVICES.md): stereo 48 kHz/16-bit isochronous = 192 bytes per ms (1.536 Mbit/s) per card [INF from format]; far below high-speed capacity, but USB 1.1 full-speed devices behind hubs consume transaction-translator bandwidth [DOC: bandwidth page]. Bus-powered cards draw from 500 mA (USB 2.0) [UNVERIFIED here; USB spec].
- **Analog quality caveats:** cheap USB sound cards often have 48 kHz fixed clocks, mono mic sharing, lower output power; ground-loop/noise considerations [INF].

### 3.3 Case C — channel pairs on a multichannel interface
- **How Windows exposes it** [DOC]: Endpoint Builder creates one endpoint per unconnected bridge pin. A 5.1/7.1 card typically has a "Speakers" bridge pin with a multichannel format, plus separate line/headphone pins. A driver that provides separate pins per stereo pair yields separate endpoints; otherwise one multichannel endpoint. Documented limitation: >8 channels not supported in shared mode for the inbox UAC2 driver; exclusive mode may allow more (UAC2 page).
- **Required abstraction** [PROPOSAL]: an *output target* = (endpoint ID, channel subset). Pipeline renders N output targets that share an endpoint by merging them into one multichannel `WAVEFORMATEXTENSIBLE` stream with a channel mask. Needed behaviours: (a) the mapping of pair -> channel indices from the endpoint's channel mask (FL/FR, FC/LFE, BL/BR, SL/SR); (b) per-pair gain, delay, mute in software (endpoint-level volume affects all pairs); (c) a single render thread/clock per endpoint (pairs on one endpoint are inherently sample-synchronous — no drift correction between them); (d) grouping in the UI ("these 3 outputs are on one device; they share volume/format/failure"); (e) validation that other channels are silent (avoid unintended signal on rear speakers); (f) feedback prevention applies per endpoint, not per pair (FEEDBACK-PREVENTION).
- **Limits**: shared mode forces the mix format (channels as configured in Windows Sound control panel); the user may have to set 7.1 for four pairs; Windows may apply channel remixing/spatial audio on the whole endpoint [HYP]; exclusive mode would silence other apps. Sample-rate/format changes affect all pairs.
- **Pro audio interfaces:** vendor WDM drivers may expose each stereo pair as its own endpoint (common behaviour, **[UNVERIFIED]**, no authoritative source found); ASIO-only paths are outside WASAPI and not supported by Sonicast (user-mode WASAPI only, per project constraints).

### 3.4 Realtek front/rear panel, jack retasking, multistream
- **[COMM / vendor manuals]** Realtek HD Audio Manager provides a playback-device option that lets front and rear outputs play two different streams simultaneously; motherboard manuals (MSI, ASRock; manualslib.com search results, not opened) say front-panel cabling must be present and the option enabled; forum threads (Tom's Guide, Tom's Hardware, ASUS ROG, TechPowerUp, via search) report mirrored sound and fixes such as changing connector type, using the generic Windows HD Audio driver (which was reported to give two separate devices), removing Realtek drivers, or using a virtual audio cable. All low confidence.
- **[DOC]** Why this happens: topology with a single host pin feeding two bridge pins yields two endpoints that cannot stream simultaneously ("mutually exclusive endpoints"); separate host pins give independent endpoints (Audio Endpoint Builder Algorithm, Learn, 2025-07-18, https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/audio-endpoint-builder-algorithm ).
- **Jack retasking:** [UNVERIFIED] no Microsoft source found; vendor UI behaviour. Retasking changes which endpoints exist at runtime -> Sonicast must react to device add/remove (DEVICE-LIFECYCLE) and never cache by jack colour.
- **Reference laptop:** one combo jack + built-in speakers; "headphone endpoint known but not present" per local inspection. On many laptops the speaker is automatically muted when headphones are plugged (driver/codec behaviour) [HYP] — would make speakers + headphones non-concurrent although both endpoints exist; to be tested.

## 4. Risks and mitigations
| Risk | Mitigation |
|---|---|
| User expects independent volume on splitter outputs | UI copy: "Outputs sharing one endpoint cannot be controlled separately"; group display |
| Weak jack drives parallel loads | Document; suggest powered amp; no software fix |
| Mutually exclusive endpoints on one adapter | Probe by opening a second stream; mark conflicting outputs; per-output failure isolation |
| Identical USB cards swapped between ports | Disambiguation UI; user confirmation of rebinding |
| Multichannel mapping surprises (wrong channel to wrong pair) | Channel-mask-driven mapping, test-tone per pair, default silent |
| 8-channel shared-mode limit | Cap pairs per endpoint at 4 in shared mode; exclusive mode only as explicit opt-in |
| Hardware auto-mute of speakers on jack insertion | Detect via endpoint state; document |

## 5. Recommendation and confidence
- Do not model "AUX" as a category. Support (a) independent endpoints (Case B) by default; (b) *endpoint + channel set* targets for Case C as a later, optional feature; (c) Case A as an unmanaged single endpoint. Confidence: **high** for Case A/B semantics (documented endpoint model), **medium** for Case C design (design proposal, driver behaviour varies), **low** for Realtek multistream behaviour (community-only).

## 6. Open questions / required hardware experiments
1. Plug a Y-splitter into the laptop jack: endpoint count, volume, audible distortion with two headphones.
2. Two USB sound cards (UAC1 and UAC2 variants): endpoint names, ID stability across ports and reboots, concurrent WASAPI shared-mode streams, hardware volume exposure, drift measurement over 30+ minutes.
3. A multichannel (5.1/7.1 or pro) interface: endpoint structure (one multichannel vs several stereo), channel masks, behaviour at 7.1 in shared mode.
4. A desktop board with Realtek front/rear: does multistream truly give separate endpoints/clock? Compare Realtek vs inbox HD Audio driver.
5. Laptop: does headphone insertion mute speaker endpoint concurrency (speaker+headphone simultaneous playback)?

## 7. Sources (accessed 2026-12-12)
- Audio Endpoint Devices — https://learn.microsoft.com/en-us/windows/win32/coreaudio/audio-endpoint-devices (updated 2025-04-15)
- Audio Endpoint Builder Algorithm — https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/audio-endpoint-builder-algorithm (2025-07-18)
- Exclusive-Mode Streams — https://learn.microsoft.com/en-us/windows/win32/coreaudio/exclusive-mode-streams (2026-07-17)
- USB Audio 2.0 Drivers — https://learn.microsoft.com/windows-hardware/drivers/audio/usb-2-0-audio-drivers (2025-10-29)
- USB Audio Class System Driver — https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/usb-audio-class-system-driver--usbaudio-sys- (2025-07-18)
- USB Bandwidth Allocation — https://learn.microsoft.com/en-us/windows-hardware/drivers/usbcon/usb-bandwidth-allocation (2025-07-18)
- Community/vendor (low confidence; via search results): Realtek multistream threads on forums.tomsguide.com, forums.tomshardware.com, rog-forum.asus.com, techpowerup.com, forum.asrock.com; motherboard manuals on manualslib.com.
