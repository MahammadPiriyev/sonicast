# LOW-LATENCY-WASAPI: shared vs exclusive, IAudioClient3, clocks, MMCSS

> Phase 04 research. Labels: **[DOC]** documented, **[SRC]** source code, **[COMMUNITY]** user/third-party report, **[HYP]** hypothesis, **[PHYS]** needs a physical test. Capture side and feedback rules are in [AUDIO-CAPTURE.md](AUDIO-CAPTURE.md) and [FEEDBACK-PREVENTION.md](FEEDBACK-PREVENTION.md); alignment in [SYNCHRONIZATION.md](SYNCHRONIZATION.md). Not repeated here.

## 1. Question / scope

Can each Sonicast render endpoint run with a smaller engine period than the default 10 ms, safely, in a multi-device mirror? Which endpoint classes support it? What do the clock and latency APIs actually report?

## 2. Summary

- Exclusive mode is unsuitable for a mirror: it takes the endpoint away from every other app and from loopback capture [DOC, S1, S2]. Use shared mode.
- Shared-mode default period is 10 ms; since Windows 10 a driver may declare smaller supported periods and an app can request one through `IAudioClient3` [DOC, S1].
- Legal periods are multiples of `fundamentalPeriodInFrames` between `minPeriodInFrames` and `maxPeriodInFrames` from `GetSharedModeEnginePeriod` [DOC, S1].
- The engine period is **per device graph, not per app**: if one client asks for a small period, all shared clients of that endpoint and mode switch to it; a later request can fail with `AUDCLNT_E_ENGINE_PERIODICITY_LOCKED` [DOC, S1]. Sonicast must treat "period is whatever the engine currently runs" as a normal outcome.
- The inbox HD Audio driver declares 128 to 480 frames (2.67 to 10 ms at 48 kHz) [DOC, S1]. USB class driver and Bluetooth values are not documented; treat as unknown until probed [HYP, PHYS].
- Smaller periods cost CPU wakeups/power and raise underrun risk; Microsoft says so explicitly [DOC, S1]. For a *mirror* there is no interactive need for low latency; the gain is lower total delay floor, mainly for video-sync mode.
- Latency is dominated by the transport for Bluetooth (tens to hundreds of ms), which no WASAPI period change affects; see [SYNC-PRIOR-ART.md](SYNC-PRIOR-ART.md).
- `GetStreamLatency` is the engine-side stream latency estimate, not an acoustic one (section 3.5).

## 3. Detailed findings

### 3.1 Shared vs exclusive for a mirror
| Aspect | Shared | Exclusive |
|---|---|---|
| Coexists with other apps, loopback capture | Yes | No: loopback invalid in exclusive; the client "seizes" the endpoint [DOC, S2, S3] |
| Engine mixing/format conversion | Yes (engine mix format, SRC if needed) | Bypassed; device format must match |
| Latency floor | Driver min period + ~1.3 ms engine (Win10+) [DOC, S1] | Driver buffer only |
| Failure isolation | Good | One app can lock the device for everyone |
Verdict: exclusive is out of scope for Sonicast (also violates "never change the user's audio setup"). [HYP derived from DOC]

### 3.2 IAudioClient3 requirements
- Interface derived from `IAudioClient2`; methods `GetCurrentSharedModeEnginePeriod`, `GetSharedModeEnginePeriod`, `InitializeSharedAudioStream` [DOC, S1, S4].
- Flow: activate `IAudioClient3`; `GetMixFormat`; `GetSharedModeEnginePeriod(fmt, ...)`; choose a legal period; `InitializeSharedAudioStream(EVENTCALLBACK, periodFrames, fmt, null)`. Handle `AUDCLNT_E_ENGINE_PERIODICITY_LOCKED` by reading the current period and using it; `AUDCLNT_E_ENGINE_FORMAT_LOCKED` when a non-default format is requested [DOC, S1].
- Format must be the engine mix format unless `AUDCLNT_STREAMOPTIONS_MATCH_FORMAT` is set through `SetClientProperties` [DOC, S1].
- The same page recommends tagging work with the MMCSS "Audio" class via Real-Time Work Queue API rather than custom threads [DOC, S1] (see 3.6).
- The process-loopback capture client does not expose `IAudioClient2/3` methods reliably per community reports (already recorded in AUDIO-CAPTURE section 3.1); low-latency applies to **render** clients only [COMMUNITY/HYP].

### 3.3 Which endpoints support small periods
- HD Audio (inbox driver): 128-480 frames at 48 kHz [DOC, S1]. Vendor codec drivers may declare more or less (`DEVPKEY_KsAudio_PacketSize_Constraints2`) [DOC, S1].
- USB Audio Class 1/2: no Microsoft documentation of minimum period found; USB audio class driver packet cadence is 1 ms frames, so 1-ms-order periods are plausible but unverified [HYP, PHYS].
- Bluetooth A2DP: audio is encoded and sent in software/controller; the WASAPI period is the buffer toward the Bluetooth audio driver, not the over-the-air latency. Whether the driver declares a period below 10 ms is device/driver specific [HYP, PHYS]. Expect `GetSharedModeEnginePeriod` min == default == 10 ms (or a multiple) on most; probe at run time.
- Rule: never assume; query per endpoint and fall back. The Sonicast WS-WIN probe (Initialize without Start, no audible output) can record min/default/max per endpoint for the maintainer's hardware [PHYS].

### 3.4 Event-driven rendering
`AUDCLNT_STREAMFLAGS_EVENTCALLBACK` with `SetEventHandle`; client fills the buffer when the event fires [DOC, S5]. With `InitializeSharedAudioStream` the event flag is the documented pattern [DOC, S1]. Polling (`Sleep` + `GetCurrentPadding`) is the older alternative and has worse wake-up jitter [HYP].

### 3.5 Clocks and latency queries
- `IAudioClock::GetPosition` returns the device position and a QPC timestamp of the measurement; `IAudioClock2::GetDevicePosition` returns the position in device units [DOC, S6]. Position relates to what the *device* has played or is playing; it is a stream position, not a measurement of sound at the listener.
- QPC value in `GetPosition` lets two endpoints be compared on one timebase; accuracy depends on the driver [DOC, S6; accuracy HYP, PHYS]. The driver DDIs allow drivers to supply their own timestamps, and Microsoft warns accurate timestamps are hard with DSP pipelines [DOC, S1].
- `IAudioClient::GetStreamLatency` returns the maximum latency for the current stream, as a `REFERENCE_TIME`; for a shared render stream it reflects the engine/endpoint path the OS knows about (buffering), not a Bluetooth codec, DAC, or acoustic delay [DOC, S7; Bluetooth non-visibility HYP, PHYS]. Label it **Estimated** in Sonicast, never Measured.
- Windows 10+ engine: ~1.3 ms for all apps [DOC, S1].

### 3.6 MMCSS
Task class "Audio" (and "Pro Audio") raise priority and protect timing; with small buffers Windows enters a mode that isolates audio-related threads including those registered via the RT work queue tagged Audio/ProAudio [DOC, S1, S8]. Use `AvSetMmThreadCharacteristics`/RT work queue on render threads; release deterministically on dispose [DOC, S8]. One wrinkle: MMCSS is per thread and the system may throttle non-multimedia work; do not leave the thread in the class while idle [HYP].

## 4. Risks and mitigations
| Risk | Mitigation |
|---|---|
| Engine period locked by another app | Accept the current period; report it via `DevicePeriodMilliseconds` |
| Another client's request changes our period mid-stream | Read period after Initialize; do not assume it persists; recalc buffers on stream-switch [HYP] |
| Small period on slow/BT driver -> glitches | Opt-in per endpoint, auto-fallback to default period on repeated underrun |
| `GetStreamLatency` misread as acoustic | Label Estimated; add calibrated output latency separately |
| Power/CPU cost | Small periods only when the mode needs it (VideoSync/LowLatency) |

## 5. Recommendation (confidence: medium-high for design, low for per-device values)

Shared mode only. Per endpoint: probe `GetSharedModeEnginePeriod`; in `LowLatency`/`VideoSync` modes request the smallest legal period at or above a safety floor (suggest 128 frames at 48 kHz, configurable); on `PERIODICITY_LOCKED` or any init failure, fall back to the default period and log the outcome; on repeated underruns revert that endpoint to default. Default (`Synchronized`) mode keeps the default period. Always report the realised period and tag latency evidence.

## 6. Open questions requiring hardware experiments
- Min/default/max period per endpoint on: onboard HDA, a USB DAC/headset, two Bluetooth headphones, HDMI.
- Does a Bluetooth endpoint accept a sub-10 ms period, and does it reduce measured end-to-end latency (acoustic, see [ACOUSTIC-CALIBRATION.md](ACOUSTIC-CALIBRATION.md))?
- Stability: underruns per hour at 128/240/480 frames with 5 endpoints.
- Does Sonicast's request change the period for other apps playing to the same endpoint (observable via another app's `GetCurrentSharedModeEnginePeriod`)?

## 7. Sources (accessed 2026-12-12 unless stated)
- S1 Low Latency Audio (drivers). https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/low-latency-audio (fetched)
- S2 Loopback Recording. https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording (via AUDIO-CAPTURE.md)
- S3 Exclusive-Mode Streams. https://learn.microsoft.com/en-us/windows/win32/coreaudio/exclusive-mode-streams (not re-fetched)
- S4 IAudioClient3. https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nn-audioclient-iaudioclient3 (not re-fetched)
- S5 Rendering a Stream. https://learn.microsoft.com/en-us/windows/win32/coreaudio/rendering-a-stream (not re-fetched)
- S6 IAudioClock / IAudioClock2. https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nn-audioclient-iaudioclock (not re-fetched)
- S7 IAudioClient::GetStreamLatency. https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-getstreamlatency (not re-fetched)
- S8 MMCSS. https://learn.microsoft.com/en-us/windows/win32/procthread/multimedia-class-scheduler-service (not re-fetched)
