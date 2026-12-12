# USB-AND-MIXED-DEVICES — USB audio devices, dongles, hubs, mixed configurations

Status: Phase 01 research (Workstream A). No hardware experiments exist; nothing is physically verified. Labels: **[DOC]** documented, **[PROPOSAL]**, **[HYP]**, **[COMM]**, **[INF]** inference, **[UNVERIFIED]**.

## 1. Scope
Multiple USB Audio Class devices (USB DACs, sound cards, headsets, wireless-headphone receiver dongles), hubs, USB bandwidth (isochronous; full vs high speed; UAC1 vs UAC2), power, drivers (inbox UAC1/UAC2), independent clocks, interfaces with multiple outputs, concurrent WASAPI sessions, and mixed configurations without device-specific pipelines. Related: WINDOWS-AUDIO.md, MULTI-AUX.md, BLUETOOTH-SCALABILITY.md (USB BT transmitters), SYNCHRONIZATION.md, PERFORMANCE-AND-SCALABILITY.md.

## 2. Key findings
- **[DOC]** USB Audio 1.0 devices use `usbaudio.sys` (AVStream, no vendor driver needed); USB Audio 2.0 devices use inbox `usbaudio2.sys` (WaveRT) since Windows 10 1703; an IHV driver, if present, takes precedence. Both appear as ordinary endpoints. (high)
- **[DOC]** Inbox UAC2 limits: one clock source (clock selector not changed), no implicit feedback for async OUT (explicit feedback endpoint required), limited support for a shared clock across multiple endpoints, >8 channels not supported in shared mode, one volume range, no Processing/Extension units with multiple input pins. Some devices therefore need vendor drivers. (high)
- **[DOC]** USB bandwidth is allocated **first-come-first-served**; isochronous devices reserve bandwidth when an alternate setting is selected; if the bus has insufficient bandwidth, later devices fail to configure/enumerate. Windows asks for the highest-bandwidth Alt setting first and falls back. (high)
- **[INF]** Audio bandwidth is small vs a high-speed bus: stereo 48 kHz/16-bit = 1.536 Mbit/s, 24-bit/96 kHz stereo = 4.6 Mbit/s; the constraint is full-speed devices behind hubs (transaction translators), many devices on one controller, and per-controller device/endpoint limits (UNKNOWN numbers), not raw throughput. Full-speed iso max packet 1023 bytes/ms [UNVERIFIED in Learn; USB 2.0 spec].
- **[DOC/INF]** Each USB audio device normally has its own clock (async mode) -> drift between devices; Sonicast needs per-output rate adaptation (SYNCHRONIZATION.md).
- **[PROPOSAL]** Mixed configurations (USB + Bluetooth + onboard + HDMI) need no device-specific pipelines if every target is just a WASAPI render endpoint with measured latency/offset and a per-output resampler.
- USB wireless receiver dongles (2.4 GHz proprietary headsets) enumerate as standard USB audio devices in most cases [HYP, UNVERIFIED]; USB Bluetooth transmitter dongles that enumerate as UAC devices (strategy 2 in BLUETOOTH-SCALABILITY.md) are the same abstraction: one USB endpoint per dongle, no Windows-visible Bluetooth state.

## 3. Detailed findings

### 3.1 Drivers
- UAC1: https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/usb-audio-class-system-driver--usbaudio-sys- (updated 2025-07-18) — AVStream minidriver; supports Type I formats, synchronous and adaptive sync, multichannel devices; "Microsoft recommends that hardware vendors use the USBAudio driver". Page text is Windows 98-2000 era; behavioural statements for Windows 11 are not restated [limitation].
- UAC2: https://learn.microsoft.com/windows-hardware/drivers/audio/usb-2-0-audio-drivers (updated 2025-10-29) — formats: PCM 8..32 bit, PCM8, IEEE float; Type III IEC61937 (AC-3, DTS, WMA). Compatible IDs `USB\Class_01&SubClass_00..03&Prot_20`. MIDI function is a separate multiple-function device on UAC1 `usbaudio.sys`. Developed by Thesycon, supported by Microsoft. Jack descriptions can be supplied via registry/OS descriptors.
- Troubleshooting: if a vendor driver is not installed first, the inbox driver may load (1703 issue: https://learn.microsoft.com/en-us/troubleshoot/windows-client/deployment/windows-10-not-install-specific-drivers-usb-audio-devices , search summary). `usb-audio-not-playing` page notes inbox WaveRT vs vendor non-WaveRT issues (search summary, not opened).
- Applicability: Sonicast does not choose drivers; it must cope with both. [HYP] Devices that only work with their vendor driver (ASIO-first pro cards) still expose WDM endpoints in most cases.

### 3.2 Bandwidth and topology
- Source: *USB Bandwidth Allocation* (Learn, updated 2025-07-18) https://learn.microsoft.com/en-us/windows-hardware/drivers/usbcon/usb-bandwidth-allocation : host controller overhead varies; high-speed hubs translating to full/low speed consume bandwidth; the system reserves iso bandwidth until the endpoint is closed or the device removed; the zero-bandwidth default Alt setting means an idle audio device reserves nothing; Device Manager's controller Advanced tab shows allocated bandwidth. Maximum isochronous transfer sizes are expressed per MaximumPacketSize (1024x HS, 256x FS).
- [INF] Capacity planning for Sonicast: 5 stereo 48 kHz/16-bit outputs = 7.7 Mbit/s of iso bandwidth — fine on one high-speed controller but problematic if all devices are full-speed behind one TT hub (not quantified here) or if devices run at 192 kHz/32-bit. Prefer spreading across root ports; xHCI controller may have limited slots/endpoints (UNKNOWN numbers; [UNVERIFIED]).
- Capturing devices (headsets with mics) double iso allocation for IN endpoint even when idle? Only when the IN alt setting is selected (zero-bandwidth default) [DOC-derived].
- Powered vs bus-powered hubs: USB 2.0 unit load 100 mA / 500 mA per port [UNVERIFIED here, USB spec]; unpowered hubs with several bus-powered DACs may brown out. Mitigation: powered hubs; show "device failed to start" per output.
- Audio-specific caveat: USB Audio Class 1 full-speed devices behind a high-speed hub use split transactions; jitter; cheap hubs unreliable [COMM-level knowledge, UNVERIFIED].

### 3.3 Clocks, formats, concurrent sessions
- Sync types: asynchronous (device clock; explicit feedback), synchronous, adaptive — all supported on OUT by inbox UAC2 (explicit feedback only for async). Therefore every async DAC drifts relative to the PC and to other DACs [DOC + INF].
- Shared mode: format is the endpoint's mix format (Control Panel "Default Format"); Sonicast resamples per output [DOC: User-Mode Audio Components]. Exclusive mode could use device-native formats but blocks others.
- Concurrent WASAPI sessions on N USB endpoints: [DOC] each endpoint has its own engine instance; nothing limits it in Learn pages; USB stack requires iso bandwidth for each active alt setting. [UNVERIFIED] numeric ceiling; measure.
- Events: for USB devices, event-driven buffer signalling is tied to IRP completions (system software moves data) -> scheduling jitter if system loaded; MMCSS "Pro Audio" elevation applies (Exclusive-Mode Streams page). Shared-mode low-period (IAudioClient3) support depends on driver/device [UNVERIFIED for USB class drivers].

### 3.4 Devices with multiple outputs
- A USB interface with several stereo outputs may expose: (a) one multichannel endpoint, (b) several endpoints, or (c) both. UAC2 jack registry values (`T<tid>_NrJacks`...) let a device describe multiple jacks per terminal. See MULTI-AUX.md Case C for the "endpoint + channel set" abstraction.
- UAC1 composite devices (headset = speaker + mic) give a Speakers/Headphones endpoint and a Microphone endpoint; a USB headset's "game/chat" dual outputs appear as two endpoints [UNVERIFIED].
- Hubs/docks with built-in DAC (monitor with USB audio, dock audio) appear as additional endpoints; their hot-plug lifecycle matches USB devices.

### 3.5 Wireless receiver dongles and USB BT transmitters
- 2.4 GHz proprietary headset dongles generally present as USB headsets (UAC) [HYP]. Latency (e.g. gaming dongles ~20-40 ms) is a vendor claim [UNVERIFIED]; each is one endpoint with own wireless link; multiple dongles share 2.4 GHz band -> interference [INF].
- USB BT/LE Audio/Auracast transmitters: vendor listings (Avantree DG60 Aura / C82 Aura 50-80 ms; Sennheiser BTD 700 "as low as 30 ms", Windows 10+) — marketing claims; whether they use Windows' inbox UAC driver is **[UNVERIFIED]** (not stated in material retrieved). See BLUETOOTH-SCALABILITY.md section 3.7.

### 3.6 Mixed configurations without device-specific pipelines
[PROPOSAL] Uniform per-output contract: endpoint ID -> mix format query -> per-output resampler (rate/channel convert) -> adaptive drift correction -> delay line (latency alignment, with user-adjustable offset since USB/BT/HDMI report latency differently) -> render client in shared mode. No code path keyed on transport; transport kind is metadata for UI and default offsets only. Per-output failure isolation covers: unplug, `AUDCLNT_E_DEVICE_INVALIDATED`, exclusive-mode takeover, USB bandwidth failure. Mixed = BT + USB + onboard + HDMI is allowed as long as each endpoint opens (WINDOWS-AUDIO.md section 3.6).

## 4. Risks and mitigations
| Risk | Mitigation |
|---|---|
| USB bandwidth/enumeration failure with many devices | Spread across ports/controllers; show per-output errors; do not raise sample rate beyond need; document hub guidance |
| Identical devices indistinguishable | Disambiguation UI; port hint |
| Vendor driver vs inbox driver differences (WaveRT, feedback, clock) | Test matrix on inbox UAC1/UAC2 and one vendor driver |
| Drift between async DACs | Adaptive resampling (SYNCHRONIZATION.md); measure 1+ hour |
| Hub power brown-out | Recommend powered hubs |
| Device sleeps (USB selective suspend) leading to underruns | Detect and recover per output; suggest disabling suspend [UNVERIFIED mechanism] |
| 2.4 GHz interference from several wireless dongles | Document; experiment |

## 5. Recommendation and confidence
Treat USB audio devices as ordinary endpoints; support N without a fixed count; surface per-output health and bandwidth failures. Rely on documented inbox drivers and avoid assuming vendor features. Confidence: **high** for driver/endpoint semantics and bandwidth-allocation behaviour (Learn); **medium** for scale predictions (no documented device-count limit, experiments required); **low** for wireless-dongle behaviour.

## 6. Open questions / required hardware experiments
1. Attach 2/3/5 USB audio devices (mix UAC1/UAC2) on root ports and on a hub; find the point where enumeration or playback fails; read controller bandwidth in Device Manager.
2. Measure inter-device drift (async USB DACs) and latency (loopback measurement) at 48 kHz.
3. Check endpoint ID stability for identical devices across ports and reboots.
4. Does a USB BT transmitter dongle enumerate with inbox UAC1/UAC2 and expose volume? Behaviour when headphone disconnects (endpoint remains?).
5. USB selective suspend effects on idle outputs.
6. xHCI controller limits on the local machine (slot/endpoint exhaustion).

## 7. Sources (accessed 2026-12-12)
- USB Audio 2.0 Drivers — https://learn.microsoft.com/windows-hardware/drivers/audio/usb-2-0-audio-drivers (2025-10-29)
- USB Audio Class System Driver (Usbaudio.sys) — https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/usb-audio-class-system-driver--usbaudio-sys- (2025-07-18)
- USB Bandwidth Allocation — https://learn.microsoft.com/en-us/windows-hardware/drivers/usbcon/usb-bandwidth-allocation (2025-07-18)
- Exclusive-Mode Streams — https://learn.microsoft.com/en-us/windows/win32/coreaudio/exclusive-mode-streams (2026-07-17)
- User-Mode Audio Components — https://learn.microsoft.com/en-us/windows/win32/coreaudio/user-mode-audio-components (2026-04-15)
- Windows 10 not installing specific USB audio drivers — https://learn.microsoft.com/en-us/troubleshoot/windows-client/deployment/windows-10-not-install-specific-drivers-usb-audio-devices (search summary only)
- Vendor (low confidence): Avantree DG60 Aura / C82 Aura (https://avantree.com/products/dg60-aura-usb-auracast-audio-adapter), Sennheiser BTD 700 (https://global.sennheiser-hearing.com/products/btd-700-closed-shop), Thesycon USB audio driver (https://thesycon.de/eng/usb_audiodriver.shtml, search result).
