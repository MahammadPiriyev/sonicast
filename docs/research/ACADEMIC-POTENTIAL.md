# Academic Potential (Phase 01, Workstream C)

> Status: research framing only, 2026-12-12. No experiments have been run. Labels:
> - **[DOC]** documented,
> - **[PROP]** proposal,
> - **[HYP]** hypothesis,
> - **[HW]** hardware-dependent,
> - **[EXP]** experimental observation (none).
>
> **Unverified** marks a citation that we could not open.

## 1. Scope

This file identifies which parts of Sonicast could support a research contribution, and which parts are ordinary
engineering. It also covers:
- relevant prior work,
- gaps and testable hypotheses,
- metrics and baselines,
- methodology, hardware and reproducibility.

It must not inflate the MVP.

## 2. Key findings

1. **Most of Sonicast is ordinary engineering.** This includes:
   - WASAPI loopback capture, fan-out and per-output resampling;
   - delay-to-slowest alignment;
   - manual offsets;
   - microphone click calibration.

   All have precedents: JACK/zita-ajbridge, PulseAudio combine-sink, PipeWire, and existing Windows tools (see
   `EXISTING-SOLUTIONS.md`).
2. **Adaptive resampling for incoherent clocks is well established.** Prior work:
   - Adriaensen (LAC 2012) gives a DLL-filtered, second-order-loop design with measured phase stability. After about
     15 s of settling, variation is under 0.5° peak-to-peak at 1 kHz (about 1.4 µs) on a 48 to 44.1 kHz test
     **[DOC]**.
   - PulseAudio's combine-sink re-adjusts output rates every `adjust_time` (default 10 s) **[DOC]**.
   - PipeWire adaptively resamples followers to the graph driver clock **[DOC]**.

   Re-implementing these on Windows is not a contribution in itself.
3. **Plausible research gaps** (to be confirmed by a systematic literature review). None of these is claimed as
   novel yet.
   - Gap 1: **quantified acoustic synchronization across heterogeneous consumer transports**, especially Bluetooth A2DP
     mixed with wired outputs, on a general-purpose OS, with hidden latencies unknown to software. We found no
     peer-reviewed measurement study of this setting in the time available. That is an absence of evidence, not
     evidence of absence.
   - Gap 2: **how well OS-reported positions (`IAudioClock`) predict acoustic presentation time** per transport. This
     can be measured.
   - Gap 3: **online detection of hidden-latency changes** (for example after a Bluetooth codec or profile change)
     without a dedicated microphone session.

## 3. Ordinary engineering versus research contribution

| Item | Category | Why |
|---|---|---|
| Lock-free fan-out, zero-alloc .NET audio path | Engineering | Known techniques |
| Per-output adaptive resampling with PI/DLL control | Engineering | Adriaensen 2012; PipeWire; PulseAudio |
| Delay-to-slowest alignment, manual offsets | Engineering | Done in VoiceMeeter and several open-source tools |
| Sweep/MLS + GCC acoustic latency measurement | Engineering (a measurement method) | Farina 2000; Rife and Vanderkooy 1989; Knapp and Carter 1976 |
| **Systematic measurement** of API-reported against acoustic latency across transports, devices and codecs, with an open dataset | **Potential research contribution** (empirical) | Gap 2 |
| **Controller design** using both OS position timestamps and buffer fill, evaluated against hidden-latency steps | **Potential contribution** (if it beats baselines) | Extends Adriaensen to the WASAPI setting with jump events |
| **Online hidden-latency estimation** (for example from an ambient microphone during normal playback) | **Potential contribution**, with high risk | Gap 3 |
| Fault-tolerant real-time routing (per-output isolation under device churn) | Mainly engineering; publishable as a systems case study only with strong measurements | |
| Low-overhead fan-out scaling | Engineering, unless it shows a non-obvious result | |

## 4. Research directions

- **RD1, cross-transport latency characterisation (top recommendation).** For each device, codec and transport,
  measure:
  - the acoustic presentation time against `t_vis` from `IAudioClock`,
  - its variance across sessions and reconnects,
  - drift in ppm against QPC.

  Output: an open dataset and an error model for H_i (the hidden latency; see `SYNCHRONIZATION.md` §4.1).
- **RD2, robust drift and offset control under discontinuities.** Compare controllers when H_i changes stepwise, for
  example on a reconnect, a codec change or an engine-period change.
- **RD3, automatic latency estimation in the user's room.** Compare calibration accuracy and repeatability across:
  - sweep, MLS and click excitations;
  - consumer microphones (USB, laptop internal);
  - listener positions.
- **RD4, perceptual acceptability for mixed headphone and speaker listening.** Determine which offsets matter when
  one listener wears Bluetooth headphones while others hear speakers. Thresholds from the loudspeaker literature
  (Litovsky et al. 1999; Moulin and Corteel 2022) may not transfer **[HYP]**.
- **RD5, fault-tolerant routing.** Measure the glitch impact on healthy outputs during device churn.

## 5. Existing literature and systems (verification status)

| Work | Relevance | Status |
|---|---|---|
| F. Adriaensen, "Controlling adaptive resampling", LAC 2012. https://kokkinizita.linuxaudio.org/papers/adapt-resamp.pdf | Core controller design; measured phase stability | **Verified** (full text read) |
| F. Adriaensen, "Using a DLL to filter time", 2005. https://kokkinizita.linuxaudio.org/papers/usingdll.pdf | Timestamp filtering | Listed on the author's page; not opened |
| zita-ajbridge documentation. https://kokkinizita.linuxaudio.org/linuxaudio/zita-ajbridge-doc/quickguide.html | Ratio "typically stable within 1 PPM" (author's statement) | **Verified** page |
| PulseAudio `module-combine-sink`. https://wiki.freedesktop.org/Software/PulseAudio/Documentation/User/Modules/ | Multi-sink with periodic rate readjustment. The page warns it "may be very CPU intensive". | **Verified** page |
| PipeWire `pipewire-props(7)`. https://man.archlinux.org/man/pipewire-props.7.en | Adaptive resampling when a "hardware clock…does not run at the same speed as the graph clock"; `resample.quality` 0 to 14 (default 4) | **Verified** page (Arch man mirror) |
| T. A. Rushton, R. Michon, S. Serafin, T. Risset, S. Letz, "Networked microcontrollers for accessible, distributed spatial audio", Frontiers in Virtual Reality 5, 2024, doi:10.3389/frvir.2024.1391987 | DLL + adaptive resampling + PLL trimming. Inter-client RTT spread about 282 µs (16-frame buffer) and 626 µs (32-frame buffer), measured by sawtooth loopback | **Verified** (article page read; partially) |
| N. J. Bryan, M. A. Kolar, J. S. Abel, "Impulse response measurements in the presence of clock drift", AES 129th Convention, 2010. https://ccrma.stanford.edu/groups/chavin/publications/AES129_ClockDrift.pdf | Drift between playback and recording devices corrupts sweep measurements; estimation and compensation methods | **Verified** (text read) |
| A. Farina, AES 108th Convention, preprint 5093, 2000. https://aes2.org/publications/elibrary-page/?id=10211 | Exponential sine sweep | **Verified** (catalogue record) |
| D. D. Rife, J. Vanderkooy, JAES 37(6):419–444, 1989. https://www.aes.org/e-lib/browse.cfm?elib=6086 | MLS | **Verified** (catalogue record) |
| C. Knapp, G. C. Carter, IEEE TASSP 24(4):320–327, 1976, doi:10.1109/TASSP.1976.1162830 | GCC time-delay estimation | **Verified** (bibliographic records) |
| R. Y. Litovsky et al., "The precedence effect", JASA 106(4):1633–1654, 1999, doi:10.1121/1.427914 | Perceptual fusion and echo thresholds | **Verified** (DOI resolves to the JASA article) |
| S. Moulin, E. Corteel, AES 152nd Convention, paper 10551, 2022 | Comb-filter coloration depends on delay, material and geometry; no universal coloration-free delay | **Verified** (text read) |
| ITU-R BT.1359-1 (1998) | A/V sync detectability and acceptability | **Verified** (ITU page; values from the PDF extract) |
| Android audio latency measurement. https://source.android.com/docs/core/audio/latency/measure | Round-trip acoustic or electrical loopback with correlation (OboeTester) | **Verified** page |
| Sonos Control API docs. https://docs.sonos.com/docs/control | States that grouped players "play the same audio in synchrony". No mechanism is published there. | **Verified** page (statement only) |
| Gabrielli, Bussolotto, Squartini, Adriaensen, "Clock skew compensation by adaptive resampling for audio networking" (AES, c. 2015) | Directly related | **Unverified**: the AES page returned 403, and the venue and year are unconfirmed |
| AES67 (audio over IP with PTP clocking) | Networked sync baseline concept | **Unverified** in this session (search quota exhausted) |
| Apple AirPlay 2 timing | Wireless multi-room sync | **No public protocol specification found or opened**. Do not cite. |
| Bluetooth LE Audio presentation delay (BAP) | Standards-based synchronized rendering | Bluetooth SIG book listed but not read. Details **unverified**. |

## 6. Testable hypotheses

- **H1** (RD1). For wired HD Audio endpoints, the acoustic minus API-visible presentation time is small and stable
  across sessions. For A2DP endpoints it is large and session-dependent.
  - Falsified if A2DP variance across reconnects is no larger than wired variance.
  - The magnitudes are left open on purpose. No numbers are assumed.
- **H2** (RD2). A DLL-filtered controller using `IAudioClock` timestamps reaches lower residual-offset variance and
  fewer re-locks than a controller on raw buffer fill (the PulseAudio-like baseline), at equal CPU.
- **H3** (RD2). With a low loop bandwidth (Adriaensen-like), ratio modulation produces spurs below the resampler's
  own noise floor on a 1 kHz test tone. This is measurable with the zita phase method.
- **H4** (RD3). Inter-output offsets estimated with a consumer USB microphone and sweep plus GCC have a repeatability
  spread small enough to separate the device-to-device differences found in H1. The criterion will be set from H1
  data.
- **H5** (RD5). With per-output threads and shared-ring cursors, an injected stall or removal on one output causes no
  underruns on the others, for N up to the real-device maximum.

## 7. Metrics, baselines and methodology

**Metrics:**
- Inter-device acoustic offset in ms, at a fixed microphone position: median, interquartile range and p95 over trials.
- Drift in ppm per device against QPC, and its stability (Allan-deviation style or windowed regression).
- Residual software-visible offset in ms.
- Underruns, overruns and re-locks per hour.
- Time to re-lock after an event.
- CPU % per output and `audiodg` CPU.
- Allocations per second on audio threads (target 0).
- Resampler THD+N and spurs.

**Baselines:**
- **B0:** no compensation (raw fan-out, no delay, no drift correction).
- **B1:** static manual delay without drift correction.
- **B2:** PulseAudio-like periodic rate readjustment from buffer fill, for example every 10 s.
- **B3:** engine-side `IAudioClockAdjustment` driven by B2's estimate.
- **B4:** existing tools, where installable (VoiceMeeter sync delay; one open-source competitor), measured acoustically.

**Measurement method (acoustic):**
1. Use a measurement microphone with a known, flat response into an audio interface whose clock is independent of
   the devices under test. Alternatively, use an electrical tap on wired outputs as a control.
2. Excitation: click trains for offset tracking, and sweeps for impulse responses.
3. Estimate the direct-path arrival with GCC.
4. Record QPC-stamped capture packets so that acoustic events can be related to `GetPosition` data.
5. Repeat at least 10 trials per condition, across at least 3 reconnect cycles.
6. Report the microphone position and room.
7. For Bluetooth headphones, use a coupler or the microphone at the earcup, and use the same method for every device.

**Long-run stability:** 2 h and 8 h soaks with periodic acoustic probes, for example a click every 60 s, logged.

## 8. Required hardware

- A measurement microphone (omnidirectional, calibrated, or at least a known model) and a USB or analog audio
  interface.
- A device matrix:
  - at least 2 A2DP headsets or speakers with different codecs (SBC, AAC, or aptX if the radio supports it),
  - at least 1 LE Audio device if available,
  - at least 2 USB audio devices,
  - at least 1 HDMI/DP display with speakers,
  - onboard analog output.
- Optionally an oscilloscope or a second interface for electrical loopback on wired outputs, as ground truth that
  excludes acoustics.
- Everything requires **PENDING HARDWARE VERIFICATION**.

## 9. Reproducibility

- Publish the following under the project licence:
  - raw capture recordings or trimmed segments,
  - QPC and position logs,
  - analysis scripts,
  - device, driver and firmware versions,
  - Windows build,
  - Bluetooth codec, where it can be determined.
- Deterministic unit tests (fake clocks with ±ppm and jitter) should accompany every controller claim.
- Separate the measurements from the release software claims. The README may cite only measured numbers, with
  conditions.

## 10. Risks and mitigations

| Risk | Mitigation |
|---|---|
| The novelty claim fails after a full literature review | Treat RD1 as a dataset or engineering-report contribution. Keep the MVP independent of research outcomes. |
| Hardware variability dominates the results | Larger device matrix; report per-device results rather than averages |
| The Bluetooth codec is not observable on Windows (it is chosen automatically **[DOC]**) | Record the codec externally if possible (headset app or sniffer), or report it as unknown |
| Research scope creeps into the MVP | Research items are post-MVP and gated by maintainer approval |

## 11. Recommendation and confidence

- Keep the MVP purely engineering.
- **Top research direction: RD1**, a cross-transport characterisation of API-reported against acoustic latency and
  drift, with an open dataset. It is low-risk, directly useful to Sonicast's calibration, and plausibly underexplored.
- RD2 (controller under discontinuities) is the natural follow-up.
- Confidence: **medium-low** that RD1 is novel enough for a peer-reviewed venue. A systematic literature search
  (Google Scholar, AES E-Library, IEEE Xplore, ACM DL) is still needed. **High** that it is useful for the product.

## 12. Open questions

- A1: Full literature review on Bluetooth A2DP latency measurement and multi-device consumer audio synchronization.
- A2: Confirm the Gabrielli et al. citation and AES67 details.
- A3: Find out whether the Bluetooth SIG BAP specification is accessible for presentation-delay details, and whether
  Windows exposes it.

## 13. Sources

All sources are listed inline in §5. Also see `SYNCHRONIZATION.md` §12 and `EXISTING-SOLUTIONS.md` §8.
