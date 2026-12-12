# ACOUSTIC-CALIBRATION: measuring relative acoustic latency and A/V offset

> Phase 04 research. Labels: **[DOC]**, **[COMMUNITY]**, **[HYP]**, **[PHYS]**. Sonicast's calibration profile contract is in the Phase 04 plan; evidence labels Measured/Estimated/Calibrated/Unobservable. Nothing here was measured; all accuracies are estimates. Source URLs listed in section 7; items without a fetched source are UNVERIFIED (general signal-processing knowledge).

## 1. Question / scope

How to measure the *relative* acoustic delay between two endpoints (and A/V offset) without special hardware, how accurate, and whether an in-app microphone calibration is worth building.

## 2. Summary

- Measure **relative** latency (endpoint X vs reference R) rather than absolute: microphone capture latency and processing cancel, and the question Sonicast needs is "how much to delay R so X and R coincide" [HYP, derived].
- A short broadband signal (click, linear chirp/sweep, or MLS) plus **cross-correlation** gives sub-millisecond delay resolution in the ideal case; real accuracy is limited by room reflections, microphone position, distance and sound speed [UNVERIFIED, S1, S2].
- Distance matters: 1 m is about 2.9 ms (speed of sound about 343 m/s) [UNVERIFIED, S3]. Place the microphone equidistant, or measure each device at the same microphone position in turn.
- A microphone path has its own input latency, but for relative measurements (two measurements through the same capture path) it cancels [HYP]. Absolute output latency requires a known loopback reference (cable) [HYP].
- Phone-based method (no code): film both devices playing a click/flash test video or record with a two-channel recorder and read offsets in an audio editor; realistic accuracy about 5-15 ms with 30-60 fps video, about 2-5 ms with 240 fps slow motion, or about 1 ms from an audio-editor waveform [HYP, PHYS].
- Privacy: the in-app method needs microphone permission, which the maintainer must grant explicitly; process audio in memory only, store the **result** (a number) never audio [policy].
- Recommendation: do **not** build in-app microphone calibration now; provide manual offset trims, the A/V offset figure and a documented phone procedure. Reconsider after the maintainer validates the phone method and wants automation.

## 3. Detailed findings

### 3.1 Test signals
| Signal | Pros | Cons |
|---|---|---|
| Click/impulse | Trivial; direct onset | Low energy, noisy results; clipped speakers; BT codecs may smear [HYP] |
| Linear chirp (sweep) | High processing gain; matched filter | Slightly more code; codec pre-echo |
| MLS / Golay | Good SNR, standard in acoustics | Needs circular correlation; sensitive to nonlinearity and clock drift [UNVERIFIED, S1] |
| Voice-band noise burst | Works with narrow codecs | Less sharp peak |
Bluetooth codecs and DSP (loudness, bass boost, spatialisation) alter transients; a chirp 1-2 s long with 200 Hz-8 kHz band is usually robust [HYP, PHYS].

### 3.2 Delay estimation
- Cross-correlate captured signal with the known reference; peak position = delay; refine with parabolic interpolation to fractions of a sample [UNVERIFIED, S2].
- Onset (threshold) detection is simpler but sensitive to level and noise; prefer correlation.
- Repeat N times and report median plus spread; reject runs with low peak-to-sidelobe ratio.

### 3.3 Relative vs absolute
- Relative: X and R played in separate runs (or simultaneously on separate channels not possible for different devices) captured by the same microphone at the same place. Each run starts a known Sonicast stream sample; capture timestamps vs render timestamps cancel offsets in the capture path. Result: delta = latency(X) - latency(R) feeds `EndpointOutputLatencyMilliseconds` as Calibrated [HYP].
- Absolute: needs an input-latency reference (cable loopback) not available for BT; skip.

### 3.4 Uncertainty sources
Acoustic path difference (position, 3 ms/m); room reflections; microphone and ADC latency (cancels for relative); phone microphone processing (AGC, noise suppression) can change timing/levels [HYP]; BT latency jitter between connections (re-connection changes it; recalibrate) [COMMUNITY/HYP]; clock drift during long chirps; codec time variation; sink-side DSP.

### 3.5 Microphone input vs output latency
Input latency is part of any capture; same value for both runs. Windows shared-mode capture ~10 ms engine period by default [DOC, S4 Low Latency page]; irrelevant for relative result if timestamps are taken from the stream position rather than arrival time [HYP].

### 3.6 Privacy and permissions
In-app calibration requires microphone access: needs the maintainer's explicit permission and a visible indicator; keep audio only in a short in-memory buffer, discard after correlation, never log waveforms; store only delay values per endpoint (ID, ms, date, conditions). No network. No background recording [policy].

### 3.7 Phone-based procedure for the maintainer (no code change)
Test clip: a video with a visible flash and an audible click at the same frame, 1 per second for 30 s.
A/V offset to a player (relative to screen):
1. Play the clip full-screen on the PC with the audio going to the device under test (BT headphones, or Sonicast copy).
2. Record with a phone at 240 fps slow motion, placing the phone between screen and the audio source (about 30 cm from the screen and device) so the flash and the click are both captured.
3. Step frame-by-frame: count frames between flash frame and click onset in the audio waveform if the phone shows it, else use the editor on the phone's recorded audio track; difference in ms = frames / fps * 1000.
4. Take the median of at least 10 clicks. Note sign: click after flash = audio late.
Audio-to-audio relative latency:
1. Place the phone microphone equidistant from the two sound sources (within 5 cm = 0.15 ms).
2. Play a click track simultaneously from both endpoints with Sonicast synchronisation OFF, then ON; record audio in a phone recorder app (stereo/mono WAV) or camera.
3. Open the WAV in an audio editor (e.g. Audacity, GPL) and measure the gap between the two click onsets with zoom; or run two takes (one device each, same position) and compare onsets.
4. Enter the delta as the residual manual trim. Revert to the previous setting after the test.
Do not move the phone between takes. Disable AGC/noise suppression in the recorder if possible.
Realistic accuracy: about 5-20 ms (60 fps video, hand-held), about 2-5 ms (240 fps), about 1-2 ms from audio waveforms with good SNR; room reflections can add error [HYP, PHYS].

## 4. Risks and mitigations
| Risk | Mitigation |
|---|---|
| False precision | Report spread and label Calibrated with date and conditions |
| BT latency changes after reconnect/codec change | Profile keyed to endpoint+codec if known; prompt to recalibrate |
| Microphone permission/privacy | Do not build in-app method without explicit approval |
| Phone audio processing | Use a recorder app with processing off; compare two takes |

## 5. Recommendation and confidence

Ship manual trims and the offset report now; document the phone procedure; defer in-app microphone calibration (needs explicit maintainer permission and a dedicated privacy design). If built later: chirp + cross-correlation, relative measurement, results as numbers only. Confidence: medium on method; low on accuracy figures until the maintainer runs it.

## 6. Open questions requiring hardware experiments
- Reproducibility: repeat the phone method 10 times on the same BT device; what is the spread?
- BT latency stability across reconnects and codecs.
- Does a click survive the BT codec well enough for onset detection, or is a chirp needed?
- Compare phone result vs a laptop-microphone cross-correlation (only with the maintainer's consent).

## 7. Sources (accessed 2026-12-12)
- S1 Impulse response measurement with sweeps / MLS (acoustics literature). https://en.wikipedia.org/wiki/Maximum_length_sequence ; https://en.wikipedia.org/wiki/Swept-sine (UNVERIFIED, not fetched)
- S2 Cross-correlation time delay estimation. https://en.wikipedia.org/wiki/Cross-correlation (UNVERIFIED)
- S3 Speed of sound. https://en.wikipedia.org/wiki/Speed_of_sound (UNVERIFIED)
- S4 Low Latency Audio (Microsoft). https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/low-latency-audio (fetched)
- Cross-reference: [AV-SYNC.md](AV-SYNC.md), [SYNC-PRIOR-ART.md](SYNC-PRIOR-ART.md), [LOW-LATENCY-WASAPI.md](LOW-LATENCY-WASAPI.md)
