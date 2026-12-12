# AUDIO-CAPTURE: capture source options for Sonicast

> Phase 01 research, Workstream B (Audio Engineer). Research and design only; nothing here is implemented.
> Date of research: 2026-12-12. Host: Windows 11 build 26300 (observed locally).
> Evidence labels: **[C]** confirmed documented capability, **[P]** architectural proposal, **[H]** engineering hypothesis, **[HW]** hardware-dependent assumption, **[L]** local static observation (read-only registry/PnP query, no audio was played), **[UNKNOWN]** needs an experiment. No runtime audio experiments have been run.

## 1. Scope

How Sonicast obtains the "Canonical Audio Stream" (see `docs/ARCHITECTURE.md`): endpoint loopback, process loopback, default-endpoint capture, a dedicated routing endpoint, virtual audio devices, Stereo Mix, and what cannot be captured at all. Feedback analysis lives in [FEEDBACK-PREVENTION.md](FEEDBACK-PREVENTION.md); render side in [MULTI-DEVICE-RENDERING.md](MULTI-DEVICE-RENDERING.md); device events in [DEVICE-LIFECYCLE.md](DEVICE-LIFECYCLE.md).

## 2. Key findings

1. **Primary: process loopback in EXCLUDE mode targeting Sonicast's own PID** (`VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK`, `PROCESS_LOOPBACK_MODE_EXCLUDE_TARGET_PROCESS_TREE`). It needs no driver, is not tied to one endpoint, and makes recursive capture of Sonicast's own output structurally impossible. Confidence: medium-high (see section 4 for the open scope question).
2. **Fallback 1: classic endpoint loopback** (`AUDCLNT_STREAMFLAGS_LOOPBACK`) on one explicitly chosen "source" endpoint, with a hard rule that the source endpoint is never a render target. Works on every Windows 10/11 build, captures only what is played to that endpoint.
3. **Optional fallback 2 (user-installed, not bundled): a third-party virtual cable endpoint** used as the Windows default output, captured via endpoint loopback. It is the only user-mode-for-us option that gives a *silent* source (no native playback on any physical endpoint), at the price of a kernel driver installed by someone else.
4. **Exact answer to the critical question (exclude-mode scope):** documentation says the process-loopback stream "is not tied to a specific audio endpoint"; community implementations describe exclude mode as hearing "every application on every render endpoint". **My conclusion: EXCLUDE captures the post-mix render streams of all processes except the target tree, across all render endpoints, not only the default one. Confidence ~75%, not verified by a listening/loopback experiment.** Experiment E-CAP-1 resolves it in ~20 minutes with two endpoints.
5. Endpoint loopback **delivers no packets while nothing is playing** on that endpoint (documented by Microsoft engineers in blog comments and worked around by GStreamer by rendering silence). Capture code must be timer-tolerant, not "one packet per period" (section 3.2).
6. **Not capturable by any user-mode method:** exclusive-mode streams, protected (DRM/PMP) content, audio that bypasses the Windows audio engine (exclusive/ASIO). Behaviour for hardware-offloaded streams is hardware-dependent [HW] (section 3.x below).
7. Minimum OS: Learn says **Windows 10 build 20348** for process loopback (one Learn page says 20438, which is almost certainly a typo); NAudio's implementation and release notes guard at **build 19041 (Windows 10 2004)**. Treat as "Windows 11 supported, Windows 10 2004+ best effort [H]".

## 3. Detailed findings

### 3.1 Process loopback (`ActivateAudioInterfaceAsync` + `AUDIOCLIENT_ACTIVATION_PARAMS`)

| Item | Finding | Label | Source |
|---|---|---|---|
| Activation | `ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, IAudioClient, PROPVARIANT{VT_BLOB -> AUDIOCLIENT_ACTIVATION_PARAMS}, handler, &op)`. Parameters: `TargetProcessId`, `ProcessLoopbackMode`. | C | S1, S2, S3 |
| Modes | INCLUDE: "Render streams from the specified process and its child processes are included". EXCLUDE: "...are excluded from the activated process loopback stream". | C | S3 |
| Min OS | "Windows 10 Build 20348" on the struct, enum and sample README pages; `ActivateAudioInterfaceAsync` page says "Windows 10 Build 20438" (inconsistent). NAudio PR #1348 says 2004 (19041); NAudio 3.0.1 notes add a 19041 platform guard (CA1416). | C / H | S1-S4, S9 |
| Endpoint binding | Sample README: capture "is not tied to a specific audio endpoint"; the point of the API is that you "don't need a separate IAudioClient for each physical device". | C | S2 |
| No target audio | "If the target process isn't rendering any audio, the capturing process receives silence." (INCLUDE case.) A third-party smoke test of EXCLUDE mode received a 10 ms PCM period with nothing playing, suggesting silent packets are delivered continuously. | C / H | S2, S10 |
| Threading | Completion handler is invoked on an MTA worker thread; must be agile (`IAgileObject`) and must outlive the callback. Rendering-device `IAudioClient` activation is listed as "explicitly safe" off the UI thread; the process-loopback virtual device is not listed either way. | C | S5 |
| Format | Sample does not call `GetMixFormat`; hard-codes PCM 16-bit 44.1 kHz stereo with `LOOPBACK \| EVENTCALLBACK \| AUTOCONVERTPCM` and `hnsBufferDuration = hnsPeriodicity = 0`. NAudio users report `GetMixFormat`/`IAudioClient2/3` methods are unavailable on this client and `GetBufferSize` can be unreliable; a Microsoft answer suggested a hard-coded format. NAudio's wrapper defaults to 44.1 kHz stereo IEEE float and allows override. | C / H | S2, S6, S9 |
| Level | One implementer reports the capture is taken **before** the endpoint's volume, mute and format are applied (level unchanged at 10% or muted). Not documented by Microsoft. | H | S11 |
| Sample rate | AUTOCONVERTPCM and SRC_DEFAULT_QUALITY exist for this client in the sample (the latter commented out "for better resampling quality"). Whether float32 48 kHz stereo is always accepted: UNKNOWN. | UNKNOWN | S2 |
| Tree semantics | Child processes included/excluded. Whether children spawned *after* activation are covered: UNKNOWN (E-CAP-4). | UNKNOWN | S1 |
| Exclusive/protected | See 3.7. | C | S7 |

**EXCLUDE-mode endpoint scope (critical).** Evidence, in decreasing weight:
1. Microsoft sample README: the API works "without a specific audio endpoint"; capture "is not tied to a specific audio endpoint" [C]. EXCLUDE is documented as "capture all system audio except that process tree".
2. A third-party Windows helper (OpenWhispr issue #3646) quotes its own source comment: it "hears every application on every render endpoint", using EXCLUDE with its own PID [secondary, unverified by me].
3. ALVR issue #3427: exclude-own-PID capture keeps the Windows default output untouched and lets PC speakers be muted independently of the headset [secondary].
4. Counter-evidence: one addon (thomas-quant/wasapi-loopback) *describes* itself as "default-endpoint audio mix except the process tree"; another package's docs are self-contradictory. These are descriptions, not measurements.
5. Microsoft documentation never states which endpoints the virtual device mixes.

Conclusion: **all render endpoints, minus the excluded tree (confidence ~75%)**. Design consequence: Sonicast must be written so that the *wrong* answer (default endpoint only) degrades gracefully: the capture start logic should record which endpoint(s) the user expects audio from and the UI should expose "capture scope: verified / unverified".

### 3.2 Endpoint loopback (`AUDCLNT_STREAMFLAGS_LOOPBACK`)

- `IAudioClient::Initialize` on a **render** `IMMDevice`, `AUDCLNT_SHAREMODE_SHARED`, flag LOOPBACK. Valid only for rendering endpoints in shared mode; exclusive mode fails with `E_INVALIDARG`; a capture endpoint returns `AUDCLNT_E_WRONG_ENDPOINT_TYPE` [C, S12, S13].
- Data is the **global mix of all shared-mode streams to that endpoint, in the device format** (`PKEY_AudioEngine_DeviceFormat`); no sample-rate conversion is performed by loopback [C, S12; S8 comment by a Microsoft engineer]. _Review note: the independent reviewer believes loopback data is delivered in the shared mix format (`GetMixFormat`, float32); initialize with `GetMixFormat` and confirm in E-CAP-3._
- Mix includes Sonicast's own streams if Sonicast renders to the same endpoint (feedback, see FEEDBACK-PREVENTION).
- **Event-driven loopback works from Windows 10 1703**; before that no events were raised and a silent render stream had to drive the capture thread [C, S13]. Target is Windows 10/11, so use `AUDCLNT_STREAMFLAGS_EVENTCALLBACK` plus a wait timeout.
- **Silence:** a Microsoft engineer's blog replies describe loopback as not producing continuous data when nothing is playing, and GStreamer works around it by rendering silence. The Learn pages do not state it. Treat as [H] with high confidence. Consequences: (a) the capture loop must wait with a timeout (e.g. 2-3 engine periods) and synthesize silence frames for the canonical stream; (b) the canonical timeline must be driven by a monotonic clock (QPC) plus device position, not by packet arrival, see SYNCHRONIZATION (other workstream).
- Packet flags: `AUDCLNT_BUFFERFLAGS_SILENT` and `DATA_DISCONTINUITY` must be honoured, not treated as fatal (blog comments show naive code aborting on them) [C/H, S8].
- Loopback is independent of endpoint volume/mute: a commenter notes muting speakers still records; endpoint-volume changes can be mirrored with `IAudioEndpointVolume::RegisterControlChangeNotify` if desired [H, S8].
- Session scope: loopback of the endpoint mixes streams from all Terminal Services sessions [C, S12].
- Session settings of a loopback session are not persistent (no change in the user's volume mixer) [C, S13].

### 3.3 Default endpoint capture and default changes

- A loopback client is bound to one `IMMDevice` for its lifetime. When the user changes the default device, **an existing loopback client keeps capturing the old endpoint** (it is still valid) [H: follows from "one IAudioClient = one connection", S13; not explicitly stated]. "Follow default" therefore must be implemented by Sonicast: on `OnDefaultDeviceChanged(eRender, eMultimedia|eConsole)` rebuild the capture client on the new default (debounced) [P].
- Roles: Windows keeps separate defaults for `eConsole`, `eMultimedia`, `eCommunications`. Most apps use `eConsole` [C, S14: "role"]. A source-endpoint rule should be explicit about which role it follows [P: eConsole].
- Process loopback sidesteps this class of problem because it is endpoint-independent, but see the native-playback caveat in FEEDBACK-PREVENTION (apps still play natively on whatever the default is).

### 3.4 Dedicated routing endpoint

Idea: capture an endpoint that nobody listens to, make it the Windows default, fan out to all physical devices. In a purely user-mode world there is no way to create such an endpoint; candidates are (a) an unused/dummy physical endpoint (e.g. an HDMI display endpoint of a monitor with no speakers, a disconnected-but-"active" jack [HW]), (b) a virtual audio device (3.5). With (a), Sonicast can render to all *other* endpoints and the "native" playback is inaudible by hardware accident. [P/HW]. Windows' own setting of the default device must be done by the user; Sonicast does not change Windows audio settings (constraint of this task and a UX principle [P]).

### 3.5 Virtual audio devices

| Option | Facts | Label |
|---|---|---|
| VB-CABLE (VB-Audio) | Donationware; installer must be run as administrator and "Reboot after installation"; Pack lists "XP to WIN11 32/64 bits/Arm64". Redistribution/bundling terms are on a separate page not read. Sonicast must **not** bundle it without reading that page (license risk). | C (S15) |
| Windows virtual audio driver samples | Microsoft publishes the `sysvad` sample (virtual audio driver) in `Windows-driver-samples/audio/sysvad`. Writing our own virtual endpoint means a kernel/UMDF audio driver that needs signing; conflicts with the project's user-mode-only constraint and local-first simplicity. Out of scope unless the maintainer asks. | C (sample exists, S16) / H (signing burden) |
| Role | A cable endpoint's render side is "silent" to the user: Sonicast loopback-captures the cable and renders to every physical device, none of which has native playback. Best symmetry/sync story (no un-delayable native copy) but needs a third-party kernel driver and the user changing the default device. | P |

### 3.6 Stereo Mix / hardware loopback capture devices

Microsoft documents these as vendor-specific "loopback devices" with inconsistent names (Stereo Mix, Waveout Mix, Mixed Output, What You Hear), often disabled and absent on many adapters; "applications that depend on them will not work on all systems" [C, S12]. Realtek-style Stereo Mix is also a *capture* endpoint with its own format and DRM behaviour. Rejected as a primary or fallback: not reliable, not universal, user must enable it, zero feedback protection (it mixes whatever the codec outputs).

### 3.7 What cannot be captured

- **Exclusive-mode streams:** "Exclusive-mode streams cannot operate in loopback mode", and an exclusive client "seizes the audio endpoint"; shared sessions can be disconnected (`DisconnectReasonExclusiveModeOverride`) [C, S12, S17]. Exclusive audio also bypasses the engine mix, so no loopback sees it [C/H].
- **Protected content:** "a trusted audio driver does not permit a loopback device to capture digital streams that contain protected content" [C, S12]. Expect silence for protected streams on endpoint loopback; process loopback behaviour for protected streams: UNKNOWN (E-CAP-6).
- **Streams that Windows routes to another process via offload** (hardware-offloaded audio): endpoint loopback still captures the engine mix; exact behaviour for hardware-offloaded streams is [HW].

### 3.8 Comparison

Scale: ++ best, + good, o neutral, - weak, -- poor.

| Criterion | A. Process loopback EXCLUDE self | B. Endpoint loopback, chosen source | C. Virtual cable + loopback | D. Stereo Mix |
|---|---|---|---|---|
| Reliability | + (new API, fewer field reports; NAudio impl. 2026) | ++ (since Vista; event-driven since 10 1703) | + (depends on 3rd-party driver) | -- (vendor) |
| Feedback prevention | ++ (own tree excluded by design) | o (rule-based: source never a target) | ++ (source is silent endpoint) | - |
| System-wide coverage | ++ if all-endpoint scope holds; ~75% | o (only apps playing to that endpoint) | + (all apps routed to cable by Windows default) | o |
| Device independence | ++ (not tied to an endpoint) | - (tied to one) | + | -- |
| UX | ++ (no user changes) | + (pick source / follow default) | - (install driver, change default) | -- |
| Driver requirement | none | none | 3rd-party kernel driver | vendor driver |
| Windows version | 20348 doc / 19041 observed | any Win10/11 | Win10/11 | any |
| Sync potential | + (continuous packets likely; clock source UNKNOWN) | + (clock = source endpoint engine; no packets in silence) | + | o |
| Complexity | o (async activation, format quirks, NAudio now supports) | + (simplest) | o | o |
| Native-playback "doubling" | present on any endpoint apps use natively | present if source is also a target (forbidden) | none | n/a |

## 4. Risks and mitigations

| Risk | Impact | Mitigation |
|---|---|---|
| EXCLUDE scope is default-endpoint only (25%) | Apps routed to non-default endpoints are not captured | Run E-CAP-1 first; UI shows "captured scope"; fall back to B per endpoint |
| Process-loopback format/buffer quirks | Init failures, wrong format | Probe order: float32/48k/stereo, PCM16/48k, PCM16/44.1k, all with `AUTOCONVERTPCM`; never read `GetBufferSize` before first event; code against `0/0` durations like the sample |
| Doc/OS gap (20348 vs 19041) | Fails on some Win10 | Treat activation failure as a capability probe; select fallback B; document supported OS = Windows 11 |
| No packets in silence (B) | Stalls, timeline gaps | Timeout + silent-frame synthesis |
| Native playback copy cannot be delayed | Echo against delayed outputs | See FEEDBACK-PREVENTION rule set |
| Third-party NAudio process-loopback code is new | Bugs | Wrap behind `ICaptureSource`; integration test per E-CAP experiments; consider hand-written COM (see LIBRARY-EVALUATION) |
| Activation-thread/apartment sensitivity | Intermittent failures | Docs: first `IAudioClient` use "should be on the STA thread" (Windows 8 note in `Initialize`); activate via `ActivateAudioInterfaceAsync` and call `Initialize` on a dedicated, known-apartment thread; test both |

## 5. Recommendation

- **Primary:** A (process loopback, EXCLUDE own process tree). **Fallback 1:** B (endpoint loopback on a chosen source endpoint; "follow default" optional). **Optional advanced fallback 2:** C (user-supplied virtual cable as source). Stereo Mix and own-driver rejected.
- Capture abstraction: `ICaptureSource` with `ProcessLoopbackExclude(selfPid)` and `EndpointLoopback(endpointId)` implementations producing float32 interleaved frames + QPC timestamps; selection by capability probe at startup, then user override.
- **Confidence:** primary 75% (scope and format quirks unverified), fallback B 95%.

## 6. Open questions / experiments (no code written yet; to run in the Phase 02 PoC)

| ID | Question | Method | Pass criterion |
|---|---|---|---|
| E-CAP-1 | Does EXCLUDE(self) capture audio played to a non-default endpoint? | Play a tone from a tone-generator app to endpoint X while default is Y; run EXCLUDE capture; also INCLUDE(tone-app PID); dump RMS | Tone present in EXCLUDE capture for non-default X => all-endpoint scope confirmed |
| E-CAP-2 | Are packets delivered during silence in EXCLUDE and INCLUDE mode? Packet cadence and `AUDCLNT_BUFFERFLAGS_SILENT` | Idle system, log GetNextPacketSize/timestamps over 60 s | Cadence stable => can drive timeline |
| E-CAP-3 | Accepted formats / `GetMixFormat` behaviour / buffer size on this client | Try format list with AUTOCONVERTPCM | Table of accepted formats |
| E-CAP-4 | Children spawned after activation covered by tree rule? | Launch child that renders audio after activation | Audio of late child excluded/included |
| E-CAP-5 | Capture level independent of endpoint volume/mute? | Change endpoint volume 100/10/mute | Constant RMS => pre-volume capture |
| E-CAP-6 | Protected content behaviour in process loopback | Play DRM video | Silence vs audio |
| E-CAP-7 | Does Sonicast's own render to endpoint A get excluded in EXCLUDE mode? | Render tone to A from the PoC, capture EXCLUDE(self) | No tone in capture |
| E-CAP-8 | Windows 10 minimum (19041 vs 20348) | Not testable here (single Windows 11 host) | Mark as unsupported unless a VM is available |

## 7. Sources

- S1 Microsoft Learn, "AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS", updated 2024-02-22. https://learn.microsoft.com/en-us/windows/win32/api/audioclientactivationparams/ns-audioclientactivationparams-audioclient_process_loopback_params
- S2 microsoft/Windows-classic-samples, ApplicationLoopback (README, `LoopbackCapture.cpp`). https://github.com/microsoft/Windows-classic-samples/tree/main/Samples/ApplicationLoopback and https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/
- S3 Microsoft Learn, "PROCESS_LOOPBACK_MODE", updated 2024-02-22. https://learn.microsoft.com/en-us/windows/win32/api/audioclientactivationparams/ne-audioclientactivationparams-process_loopback_mode
- S4 Microsoft Learn, "ActivateAudioInterfaceAsync", updated 2026-08-21. https://learn.microsoft.com/en-us/windows/win32/api/mmdeviceapi/nf-mmdeviceapi-activateaudiointerfaceasync
- S5 same page as S4 (threading/agile remarks).
- S6 NAudio issue #878 "Capture specific process with WasapiLoopbackCapture" (closed 2026-06-25 via PR #1348). https://github.com/naudio/NAudio/issues/878
- S7 Microsoft Learn, "Exclusive-Mode Streams", updated 2026-07-17. https://learn.microsoft.com/en-us/windows/win32/coreaudio/exclusive-mode-streams
- S8 Matthew van Eerde, "Sample - WASAPI loopback capture (record what you hear)" and comment thread (Microsoft engineer replies). https://learn.microsoft.com/en-us/archive/blogs/matthew_van_eerde/sample-wasapi-loopback-capture-record-what-you-hear (status: archived blog; comments are informal, hence [H]).
- S9 NAudio PR #1348 "Implement per-process WASAPI loopback capture" (merged 2026-06-25) and NAudio release notes 3.0.0/3.0.1. https://github.com/naudio/NAudio/pull/1348 , https://github.com/naudio/NAudio/releases
- S10 nyxways/mediaway PR #99 (third-party smoke test, Windows 11 26100). https://github.com/nyxways/mediaway/pull/99
- S11 alvr-org/ALVR issue #3427; OpenWhispr issue #3646. https://github.com/alvr-org/ALVR/issues/3427 , https://github.com/OpenWhispr/openwhispr/issues/3646
- S12 Microsoft Learn, "Loopback Recording", updated 2025-04-16. https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording
- S13 Microsoft Learn, "IAudioClient::Initialize", updated 2025-09-05. https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-initialize
- S14 Microsoft Learn, "Device Events", updated 2025-03-11. https://learn.microsoft.com/en-us/windows/win32/coreaudio/device-events
- S15 VB-Audio, "VB-CABLE Virtual Audio Device". https://vb-audio.com/Cable/
- S16 Microsoft Learn, "Low Latency Audio" (references sysvad sample). https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/low-latency-audio
- S17 Microsoft Learn, "IAudioSessionEvents::OnSessionDisconnected". https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessionevents-onsessiondisconnected
