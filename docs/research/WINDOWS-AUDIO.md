# WINDOWS-AUDIO — Windows audio architecture, endpoints, transports

Status: Phase 01 research (Workstream A). No hardware experiments have been run; there are **no experimental observations** in this file. Evidence labels used throughout: **[DOC]** documented behaviour, **[PROPOSAL]** architectural proposal, **[HYP]** engineering hypothesis, **[HW]** hardware-dependent assumption, **[COMM]** community report (low confidence), **[UNVERIFIED]** no authoritative source found.

## 1. Scope
How Windows models audio so that Sonicast can treat "independently accessible render endpoint" as its core abstraction: audio engine, endpoints vs adapter devices vs KS filters, Audio Endpoint Builder, shared vs exclusive mode, transports (HD Audio, USB Audio Class 1/2, Bluetooth A2DP/HFP/LE Audio, HDMI/DP display audio, virtual endpoints), the mapping physical device -> logical endpoint(s), and concurrent rendering to several endpoints by one process. Bluetooth scalability is in BLUETOOTH-SCALABILITY.md, analog topologies in MULTI-AUX.md, USB in USB-AND-MIXED-DEVICES.md, the per-configuration matrix in MULTI-DEVICE-COMPATIBILITY.md. Capture, feedback prevention, rendering mechanics and synchronization are covered by other research files (AUDIO-CAPTURE, FEEDBACK-PREVENTION, MULTI-DEVICE-RENDERING, SYNCHRONIZATION).

## 2. Key findings
- **[DOC]** An *endpoint device* is the user-facing abstraction (speakers, headphones, microphone); an *adapter device* is a piece of hardware on an audio adapter (DAC, volume controls). Applications address endpoints, not adapter devices. (high)
- **[DOC]** `AudioEndpointBuilder` creates one endpoint per *unconnected bridge pin* it finds in KS topology of any `KSCATEGORY_AUDIO` interface, so the number of endpoints is decided by the driver's topology, not by the number of physical connectors. (high)
- **[DOC]** Topology caveat: one host pin wired to two bridge pins produces two endpoints that are **mutually exclusive** (streaming to one prevents streaming to the other). Endpoint count therefore does not guarantee concurrent playback. (high)
- **[DOC]** Endpoint states are Active / Unplugged (jack detection) / Not present; endpoint IDs persist across reboots. Endpoint buffers can only be created for devices that are physically present. (high)
- **[DOC]** Shared mode: one audio engine (`audiodg.exe`) mixes all app streams per endpoint in a fixed mix format; exclusive mode gives one client the whole endpoint and silences everything else. Sonicast should use shared mode (IAudioClient3 low-period shared streams exist since Windows 10). (high)
- **[DOC]** Windows' driver model covers integrated, USB, Bluetooth and HDMI audio under one endpoint model; transports differ only in the driver below the endpoint. (high)
- **[DOC]** On Windows 11 a Bluetooth Classic headset gets a **single unified output endpoint** (A2DP and HFP merged; profile switches automatically). On Windows 10 it had separate "Stereo" and "Hands-Free" endpoints. (high)
- **[PROPOSAL]** Concurrent rendering to many endpoints from one process is architecturally allowed (each endpoint is activated independently with its own `IAudioClient`), but **no Microsoft document states a numeric maximum or guarantees simultaneity across heterogeneous transports** — see MULTI-DEVICE-COMPATIBILITY.md. (medium)

## 3. Detailed findings

### 3.1 Audio engine and services
Source: *Windows Audio Architecture* (Microsoft Learn, updated 2025-07-18) https://learn.microsoft.com/windows-hardware/drivers/audio/windows-audio-architecture
- [DOC] Audio engine = Audio Device Graph (`audiodg.exe`) loading `audioeng.dll`; mixes streams and loads APOs. Audio service (`audiosrv.dll`) sets up streams and applies policy (ducking, background audio). `audioendpointbuilder.exe` discovers devices and creates software endpoints. Drivers follow the port-miniport model and cover integrated speakers/mics, headsets, USB, Bluetooth and HDMI.
- [DOC] WASAPI is the recommended low-level streaming API. The page also lists MMDevice/DeviceTopology/EndpointVolume as "not recommended for Windows applications" and Windows.Devices.Enumeration as the recommended enumeration API. Applicability: Sonicast still needs `IMMNotificationClient`-style events (DEVICE-LIFECYCLE) — the page's note is guidance, not removal; verify in LIBRARY-EVALUATION. Confidence: high (doc), medium (applicability).

Source: *User-Mode Audio Components* (Microsoft Learn, updated 2026-04-15) https://learn.microsoft.com/en-us/windows/win32/coreaudio/user-mode-audio-components
- [DOC] Shared mode: client writes to an endpoint buffer, engine mixes; stream must use the engine's mix format (or similar) so Sonicast must resample/convert per output. Exclusive mode: any format the endpoint supports, one client only. Only PCM can be mixed (non-PCM only in exclusive).
- [DOC] Driver stacks by bus: HD Audio via system `Hdaudio.sys` (no vendor driver required); USB via `Usbaudio.sys` (AVStream) — the page predates UAC2 inbox driver. "In shared mode, several clients can share the captured stream from an audio hardware device" (relevant to loopback).
- [DOC] MMCSS task names "Audio" / "Pro Audio" for threads servicing endpoint buffers.

### 3.2 Endpoints vs adapter devices vs KS filters
Sources: *Audio Endpoint Devices* (Learn, updated 2025-04-15) https://learn.microsoft.com/en-us/windows/win32/coreaudio/audio-endpoint-devices ; *Audio Endpoint Builder Algorithm* (Learn, updated 2025-07-18) https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/audio-endpoint-builder-algorithm
- [DOC] The PnP manager registers *adapter devices*; the endpoint manager registers *endpoints*. External buses (USB) support PnP detection; the endpoint-to-adapter connection (jack) does not, except where the hardware supports **jack-presence detection**, in which case endpoints appear/disappear with the plug.
- [DOC] Algorithm: find unconnected bridge pins -> create an endpoint per pin (form factor from the pin category GUID, e.g. `KSNODETYPE_SPEAKER`) -> require a path to a PCM/AC3/WMV host pin -> set state -> optionally default. Speaker endpoint name is hard-coded to "Speakers".
- [DOC] "Hidden endpoints" (two host pins -> one bridge pin) and "splitters" (one host pin -> two bridge pins, endpoints mutually exclusive) are documented *suboptimal topologies*; the recommended design gives each bridge pin its own host pin.
- Implications for Sonicast [PROPOSAL]: (a) Identify outputs by endpoint ID (persistent) + form factor, never by name or physical connector. (b) Treat "N endpoints from one adapter" as a **group with possible mutual exclusion**; detect failure to open/start a second stream and report it per output (failure isolation). (c) A single physical device can expose several endpoints and several jacks can collapse to one endpoint — exactly the cases in MULTI-AUX.md.

### 3.3 Shared vs exclusive mode
Source: *Exclusive-Mode Streams* (Learn, updated 2026-07-17) https://learn.microsoft.com/en-us/windows/win32/coreaudio/exclusive-mode-streams
- [DOC] Exclusive mode seizes the endpoint and silences all other audio; users can disable it per device; by default exclusive requests preempt shared streams. Session volume interfaces (`ISimpleAudioVolume` etc.) do not affect exclusive streams; endpoint volume does.
- [DOC] Tip in the page: since Windows 10, `IAudioClient3` shared-mode streams can use very small periods (down to `GetSharedModeEnginePeriod`) with latency "comparable to exclusive mode".
- [PROPOSAL] Default to shared mode for every output (works alongside other apps, no format restrictions on Sonicast beyond mix format); offer exclusive only as an opt-in for DAC/bit-perfect use. Per-output volume: use session volume in shared mode. Confidence: medium (design choice, to be settled in MULTI-DEVICE-RENDERING).

### 3.4 Transports

**HD Audio (onboard codecs, e.g. Realtek).** [DOC] System `Hdaudio.sys` / UAA class driver works without a vendor driver (https://learn.microsoft.com/en-au/WINDOWS-HARDWARE/DRIVERS/audio/high-definition-audio-ddi, listed by search; page not opened). A vendor driver defines the topology, hence the endpoints. Realtek multi-streaming and jack retasking: see 3.5.

**USB Audio Class.** [DOC] UAC1: `usbaudio.sys` (AVStream minidriver; loads automatically for compliant devices; Microsoft recommends it over proprietary drivers) https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/usb-audio-class-system-driver--usbaudio-sys- (updated 2025-07-18). UAC2: `usbaudio2.sys`, WaveRT, inbox since Windows 10 1703, IHV drivers take precedence https://learn.microsoft.com/windows-hardware/drivers/audio/usb-2-0-audio-drivers (updated 2025-10-29). Details and limits in USB-AND-MIXED-DEVICES.md.

**Bluetooth Classic.** [DOC] A2DP (stereo playback), HFP (mono playback + capture); codecs by Windows version: SBC, aptX classic, AAC (Windows 11 21H2+), aptX Adaptive (24H2, select Qualcomm radios); Windows picks the first codec supported by both sides — an app cannot choose. Windows 11: unified endpoint; Windows selects HFP when an app opens the input endpoint or opens an output stream with category *Communications*. https://learn.microsoft.com/windows-hardware/drivers/bluetooth/bluetooth-classic-audio (updated 2025-07-18). Details in BLUETOOTH-SCALABILITY.md.

**Bluetooth LE Audio.** [DOC] Introduced in Windows 11 22H2 (KB5026446). Needs vendor-specific audio path (VSAP, ACX-based) because Core 5.3 has no standard HCI path for ISO audio data; one "audio device" (single device or a set, e.g. left+right buds) composes **one endpoint** https://learn.microsoft.com/en-us/windows-hardware/drivers/bluetooth/bluetooth-low-energy-audio (updated 2025-08-27). User requirements page: Windows 11 22H2+, OEM LE Audio drivers for radio and codec, "Use LE Audio when available" toggle https://support.microsoft.com/en-us/windows/check-if-your-windows-11-pc-supports-bluetooth-low-energy-audio-2b79c085-0353-4467-8306-ebb2657a91de.

**HDMI / DisplayPort display audio.** [DOC] The architecture page lists HDMI audio among supported external audio devices. Display audio comes from the GPU driver package (HD Audio codec in the GPU) — "NVIDIA/AMD/Intel Display Audio" in Device Manager is **[COMM]** (Microsoft Q&A threads, not opened in full). [HYP] Each connected display/sink yields its own endpoint; endpoints may become Unplugged when a monitor sleeps or is disconnected; sink-side audio delay (lip-sync) is unknown to Windows -> manual calibration (SYNCHRONIZATION). Confidence: low-medium; needs experiment on the local machine's HDMI/DP endpoint.

**Virtual endpoints.** [DOC] Microsoft ships sample virtual audio drivers (SYSVAD, Simple Audio Sample, SDCA VAD) that expose virtual endpoints https://learn.microsoft.com/en-us/samples/microsoft/windows-driver-samples/sysvad-virtual-audio-device-driver-sample (search result; not opened). They are **kernel-mode drivers** — outside the user-mode constraint. [PROPOSAL] Sonicast must not require one; third-party virtual cables appear as ordinary endpoints and should be selectable as output or capture sources (and flagged as feedback risks, FEEDBACK-PREVENTION).

### 3.5 Physical device -> logical endpoints
- **One device -> several endpoints:** [DOC] Windows 11 Bluetooth headset = 1 output (+1 input if HFP); Windows 10 = Stereo + Hands-Free outputs. A GPU with several displays -> several display-audio endpoints [HYP]. A laptop codec -> "Speakers" + "Headphones" (+ mic) [HYP, matches local observation of a known-but-absent headphone endpoint, Unplugged state per Endpoint Builder doc].
- **Several jacks -> one endpoint:** [DOC] if the driver topology has one bridge pin per function (e.g. multichannel speaker set), the 3-jack rear panel of a sound card can present as one 5.1/7.1 "Speakers" endpoint; USB Audio 2.0 driver supports describing multiple jacks of one terminal via registry/OS descriptors (`T<tid>_NrJacks`, `ChannelMapping`) and returns them through `KSPROPERTY_JACK_DESCRIPTION`. Shared mode cannot exceed 8 channels for the inbox UAC2 driver ("limitation of the Windows audio stack").
- **Jack retasking:** [UNVERIFIED] no Microsoft page located. Community and vendor manuals show Realtek drivers let users change a jack's function (line-in <-> line-out/headphone); the endpoint set then changes. Treat as dynamic endpoint creation/removal (DEVICE-LIFECYCLE).
- **Realtek multi-streaming:** [COMM / vendor manuals] The Realtek HD Audio Manager has a playback option that makes front and rear panel outputs separate devices playing different streams; motherboard manuals (MSI, ASRock; manualslib pages found via search, not opened) say the front-panel jack must be wired/enabled first; many users report both jacks mirroring. Inference: this corresponds to the documented splitter-vs-separate-host-pin topology difference. Laptops with a single combo jack typically lack this feature [HYP]. Confidence: low.

### 3.6 Concurrent rendering by one process
- [DOC] The core audio APIs let a client open any present endpoint via `IMMDevice::Activate(IAudioClient)`, each with its own endpoint buffer; the engine mixes per endpoint. Nothing in Learn limits the number of simultaneously open render clients per process. [UNVERIFIED] No documented numeric endpoint/stream cap was found (search of Learn core-audio pages); treat as UNKNOWN and measure (PERFORMANCE-AND-SCALABILITY).
- [DOC] Exceptions: endpoints that are mutually exclusive by topology (3.2), endpoints in exclusive use by another app, devices whose driver does not support concurrent streams.
- [HYP] Cross-transport simultaneity (e.g. HD Audio + USB + Bluetooth + HDMI) works because each transport has an independent driver stack and clock; the engine runs one graph per endpoint. Clocks are independent -> drift (SYNCHRONIZATION).

## 4. Risks and mitigations
| Risk | Mitigation |
|---|---|
| Endpoint != independent output (mutually exclusive topology, mirrored jacks) | Detect at start; mark output "unavailable concurrently"; group view of endpoints from the same adapter |
| Unified BT endpoint switches to HFP when any app opens the mic or a Communications stream | Sonicast uses non-communications category, never opens input endpoints of BT targets; warn the user |
| Endpoint names unstable/duplicated (identical USB cards) | Key on endpoint ID + container/parent device, show disambiguation |
| Exclusive-mode apps starve shared outputs | Detect `AUDCLNT_E_DEVICE_IN_USE`; isolate failure per output |
| Docs recommend Windows.Devices.Enumeration over MMDevice | Evaluate both in LIBRARY-EVALUATION; keep a thin abstraction |

## 5. Recommendation and confidence
Adopt **endpoint ID** as the unit of routing; do not model physical connectors. Use shared-mode WASAPI with per-output pipelines; treat "group of endpoints on one adapter" as a first-class condition that can fail at open time. Treat virtual endpoints as ordinary endpoints. Confidence: **high** for the endpoint model and shared/exclusive semantics (primary Microsoft docs); **medium** for concurrency across transports (no explicit guarantee; needs experiments).

## 6. Open questions / required hardware experiments
1. Open N simultaneous shared-mode render clients to local endpoints (Realtek speakers, HDMI/DP, paired AirPods Pro) — do all run glitch-free? Record CPU and engine behaviour.
2. Does plugging a headphone into the combo jack mute the speaker endpoint in hardware/driver (making speakers+headphones non-concurrent)?
3. Does the HDMI/DP endpoint go Unplugged when the monitor sleeps? Enumerate states with a test harness.
4. Any observable cap on concurrently active render clients per process / per machine?
5. Does a Realtek front/rear (or the inbox HD Audio driver) split exist on desktop test hardware?

## 7. Sources (all accessed 2026-12-12)
- Windows Audio Architecture — https://learn.microsoft.com/windows-hardware/drivers/audio/windows-audio-architecture (updated 2025-07-18)
- User-Mode Audio Components — https://learn.microsoft.com/en-us/windows/win32/coreaudio/user-mode-audio-components (2026-04-15)
- Audio Endpoint Devices — https://learn.microsoft.com/en-us/windows/win32/coreaudio/audio-endpoint-devices (2025-04-15)
- Audio Endpoint Builder Algorithm — https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/audio-endpoint-builder-algorithm (2025-07-18)
- Exclusive-Mode Streams — https://learn.microsoft.com/en-us/windows/win32/coreaudio/exclusive-mode-streams (2026-07-17)
- USB Audio Class System Driver (Usbaudio.sys) — https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/usb-audio-class-system-driver--usbaudio-sys- (2025-07-18)
- USB Audio 2.0 Drivers — https://learn.microsoft.com/windows-hardware/drivers/audio/usb-2-0-audio-drivers (2025-10-29)
- Bluetooth Classic Audio — https://learn.microsoft.com/windows-hardware/drivers/bluetooth/bluetooth-classic-audio (2025-07-18)
- Bluetooth LE Audio — https://learn.microsoft.com/en-us/windows-hardware/drivers/bluetooth/bluetooth-low-energy-audio (2025-08-27)
- Check if a Windows 11 PC supports Bluetooth LE Audio — https://support.microsoft.com/en-us/windows/check-if-your-windows-11-pc-supports-bluetooth-low-energy-audio-2b79c085-0353-4467-8306-ebb2657a91de (no date shown)
- Sample audio drivers (SYSVAD etc.), search result only — https://learn.microsoft.com/en-us/samples/microsoft/windows-driver-samples/sysvad-virtual-audio-device-driver-sample
- Community/vendor (low confidence, via search snippets): Realtek multi-streaming discussions and motherboard manuals on manualslib.com; Microsoft Q&A display-audio threads.
