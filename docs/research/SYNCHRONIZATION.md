# Synchronization Research (Phase 01, Workstream C)

> Status: research and design only. Nothing here is implemented or measured.
> Author role: Synchronization Engineer. Date: 2026-12-12.

**Evidence labels used in this file**

| Label | Meaning |
|---|---|
| **[DOC]** | Confirmed documented capability or behaviour (source cited) |
| **[PROP]** | Architectural proposal for Sonicast |
| **[HYP]** | Engineering hypothesis, to be tested |
| **[HW]** | Hardware-dependent assumption (varies by device, driver or radio) |
| **[EXP]** | Experimental observation. **None yet**: no measurements have been taken in this project |

Numbers are labelled **documented** (with source), **estimated** (with the reasoning) or **measured** (none so far).

---

## 1. Scope

This file covers time alignment and long-term stability of one captured stream rendered to N Windows render
endpoints, each with its own clock and latency. It covers:
- what Windows timing APIs report,
- the shared QPC timeline,
- drift estimation and adaptive resampling,
- buffer-fill control,
- per-endpoint delay alignment, including the native source endpoint, which cannot be delayed,
- manual and acoustic calibration,
- re-sync after lifecycle events,
- pairwise transport considerations,
- staged sync objectives.

Related files:
- Capture details: `AUDIO-CAPTURE.md`.
- Rendering and endpoint model: `MULTI-DEVICE-RENDERING.md` and `ENDPOINT-ABSTRACTION.md`.
- Bluetooth codecs and capacity: `BLUETOOTH-SCALABILITY.md`.
- Reconnect events: `DEVICE-LIFECYCLE.md`.
- Resampler licences: `LIBRARY-EVALUATION.md`.
- CPU and memory: `PERFORMANCE-AND-SCALABILITY.md`.

## 2. Key findings

1. **There are four points in time per sample, and Windows exposes only the first three.**
   - Submitted: the app's write position.
   - Consumed by the engine: `GetCurrentPadding`.
   - Reported as playing by the device: `IAudioClock::GetPosition` plus a QPC timestamp.
   - Acoustically heard: not exposed by any API.

   Microsoft documents `GetPosition` as "the stream position of the sample that is currently playing through the
   speakers" **[DOC]**. That is a driver-reported value. For Bluetooth, the codec, the radio link and the headset's
   jitter buffer sit downstream of the host driver. No Windows API that we found reports that part **[DOC]** (no API
   found) / **[HYP]** (that it is absent from `GetPosition`).
2. **`GetStreamLatency` is not end-to-end latency.** It is documented as the "maximum latency for the current
   stream", fixed for the client's lifetime, and meant to size the minimum write per pass **[DOC]**. It must not be
   used as the alignment value for Bluetooth, or uncritically for any endpoint.
3. **QPC is a suitable shared monotonic timeline.**
   - QPC is monotonic, has a resolution of 1 µs or better, and is consistent across cores **[DOC]**.
   - WASAPI stamps render positions (`GetPosition`) and capture packets (`IAudioCaptureClient::GetBuffer`) in QPC
     units of 100 ns **[DOC]**.
4. **Device clocks drift independently, so adaptive resampling is required for multi-hour stability.**
   - PC crystals are typically ±30 to 50 ppm and rarely up to 500 ppm **[DOC — exact wording to re-verify, flagged in review]** (Microsoft QPC article, about PC
     timer crystals; assuming audio clocks are similar is **[HW]**).
   - At a 50 ppm relative error, offset accumulates at about 3 ms per minute, or 180 ms per hour (**estimated**,
     arithmetic only).
5. **Do not control the loop on raw buffer fill.**
   - Adriaensen (LAC 2012) shows that raw fill is unobservable or noisy and jumps by whole periods. A working
     controller filters timestamps (a delay-locked loop, DLL) and drives a second-order loop at a very low bandwidth.
   - In that implementation the loop bandwidth is about 0.05 Hz, with a faster initial lock and about 15 s to settle
     **[DOC]** (paper, for JACK/ALSA; transfer to WASAPI is **[HYP]**).
6. **Windows offers a built-in alternative to an app-side resampler.** `AUDCLNT_STREAMFLAGS_RATEADJUST` with
   `IAudioClockAdjustment::SetSampleRate` makes the shared-mode engine resample a render stream at an app-set rate
   **[DOC]**. However:
   - the allowed range is not documented (the call returns `E_INVALIDARG` when out of range),
   - it must not be called from a real-time thread **[DOC — re-verify wording, flagged in review]**,
   - its quality is not documented.

   This is a candidate for evaluation, not a default.
7. **Alignment means delaying faster outputs to match the slowest.** The native source endpoint (the one being
   loopback-captured) cannot be delayed. Outputs can only be aligned to it if their own minimum latency is no larger
   than its acoustic latency. Otherwise the source endpoint must be inaudible, or the user must accept that it leads
   (**[PROP]**; see §5.4).
8. **Any added alignment delay also worsens audio-to-video sync** for video playing on the PC. ITU-R BT.1359-1 gives
   detectability thresholds of about +45 ms (sound early) and −125 ms (sound late) **[DOC]**. This creates a real
   trade-off with "delay to slowest".
9. **Acoustic measurement is the only ground truth for "heard together".**
   - Established methods: an exponential sine sweep (Farina 2000), an MLS (Rife and Vanderkooy 1989), and
     generalized cross-correlation time-delay estimation (Knapp and Carter 1976) **[DOC]**.
   - Comparable open-source tools already ship microphone click calibration, for example SoundSync. See
     `EXISTING-SOLUTIONS.md`.
10. **Perceptual tolerances depend on the content, the level and the geometry.**
    - The precedence-effect window is about 5 to 10 ms for clicks and about 30 ms for speech (Moulin and Corteel 2022,
      citing Litovsky et al. 1999) **[DOC]**.
    - "There is no universal coloration-free delay range" for comb filtering (Moulin and Corteel 2022) **[DOC]**.

    Sonicast should therefore state objectives as measured offsets with stated conditions, not as one universal ms
    threshold.

## 3. What Windows APIs actually represent

### 3.1 Four points in time

```
 app write (submitted) ──► engine read (processed) ──► driver/device position ("playing") ──► [hidden: DSP, codec,
 IAudioRenderClient          GetCurrentPadding           IAudioClock::GetPosition + QPC         BT radio, headset
 ReleaseBuffer               decreases                   IAudioClock2::GetDevicePosition        buffer, DAC, air]
                                                                                                ──► acoustically heard
```

| Point | API | What the docs say | Applicability and limits | Confidence |
|---|---|---|---|---|
| Submitted | `IAudioRenderClient::ReleaseBuffer`. The app counts frames written, W. | The app knows exactly how many frames it has written. | Pure software counter. | High |
| Queued, not yet read by the engine | `IAudioClient::GetCurrentPadding` | For shared-mode render, the padding is "the number of audio frames that are queued up to play in the endpoint buffer" **[DOC]**. | Granular: it changes once per engine pass. Latency through the buffer is "determined solely by the separation between the client's write pointer and the engine's read pointer" **[DOC]** (`Initialize` remarks). | High |
| Reported as playing | `IAudioClock::GetPosition` returns `(p, qpc)`, with `GetFrequency` giving f. | p is "the stream position of the sample that is currently playing through the speakers". qpc is when the device read that position, in 100 ns units. p/f gives seconds. Position stays 0 "until the audio data has had time to propagate…to the rendering endpoint device". It is monotonic. Under high-priority events it can return `S_FALSE` (inaccurate) in exclusive mode **[DOC]**. | Accuracy depends on the driver. WaveRT drivers may supply presentation timestamps through `IMiniportWaveRTOutputStream`. Microsoft tells DSP drivers to "factor in any constant delays", which implies not all do **[DOC]**. Whether Bluetooth drivers include codec and air latency is unknown **[HYP]**. | Medium |
| Raw device position | `IAudioClock2::GetDevicePosition` | "Unprocessed value…directly from the hardware", in frames at the device rate, shared mode only **[DOC]**. | Useful for estimating the device-rate clock independently of the engine's mix-rate conversion. | Medium |
| Heard | None | The Microsoft low-latency article defines render latency as submission "until the time that it's heard from the speakers", and measures it with pulse plus microphone loopback tools **[DOC]**. | Requires acoustic measurement. | High (that no API exists) |

### 3.2 Latency-related values and what they are not

| Value | Documented meaning | Do NOT use it as |
|---|---|---|
| `IAudioClient::GetStreamLatency` | "Maximum latency for the current stream". It does not change for the `IAudioClient` lifetime. Use it to compute the minimum write per pass **[DOC]**. | End-to-end or acoustic latency. Bluetooth hidden latency is not documented to be included. |
| `GetDevicePeriod` and `IAudioClient3::GetSharedModeEnginePeriod` | Engine period, plus the legal periods: multiples of the fundamental period between min and max. The default is 10 ms unless a low-latency client requests smaller. If one client requests small buffers, all clients on that endpoint and mode switch to that size **[DOC]**. | A per-stream constant. Another app can change the engine period while Sonicast runs. |
| `KSPROPERTY_RTAUDIO_HWLATENCY` (`KSRTAUDIO_HWLATENCY`: FIFO size, chipset delay, codec delay) | Driver-reported hardware latency for WaveRT drivers **[DOC]**. | Something user mode can rely on. It is a kernel-streaming pin property with no documented user-mode WASAPI path, and it is not a Bluetooth link latency. |
| `KSPROPERTY_AUDIO_LATENCY` | General kernel-streaming stream delay or buffering **[DOC]** (search result; page not opened in full). | Same caveat. |
| Engine latency (Windows 10 and later) | "Reduced to 1.3 ms for all applications" in the render path; APO latency "varies" **[DOC]**. | A total. It excludes driver, hardware and transducer stages. |

### 3.3 Bluetooth specifics

- **A2DP codec selection is automatic and not exposed to apps.** Windows picks the first codec that both sides
  support, in this order: aptX Adaptive (24H2, select Qualcomm radios), AAC (Windows 11), aptX Classic, SBC
  **[DOC]**. Latency depends on the codec **[HW]**, so a codec change silently changes the hidden latency.
- **Profile switching changes the transport.** On Windows 11, opening the headset microphone, or creating a render
  stream with category `Communications`, switches the device to HFP. Windows resamples to 8 or 16 kHz **[DOC]**.
  - Sonicast must never open a Bluetooth headset microphone. This includes using it for calibration.
  - Sonicast must never tag render streams `Communications` **[PROP]**.
  - A profile switch is a re-sync trigger.
- **AVDTP delay reporting** is a Bluetooth mechanism that lets a sink report its delay to the source. Android (AVDTP
  1.3 delay reports feeding audio HAL latency) and BlueZ (2024 patch series) implement it **[DOC]** (commit and patch
  pages).
  - We found **no Microsoft documentation** that Windows consumes A2DP delay reports or exposes them to apps.
  - A Microsoft Q&A user reports that Windows does not appear to compensate. This is anecdotal: **[HYP]**, low
    confidence.
  - Treat Bluetooth hidden latency as unknown to software.
- **LE Audio** (Windows 11 22H2 and later) uses isochronous channels with BAP QoS configurations through a
  vendor-specific audio path (ACX) **[DOC]**. BAP defines a *presentation delay*, which in principle makes rendering
  time explicit (Bluetooth SIG LE Audio book; seen only as a chapter listing, **[HYP]** for details).
  - Windows "Shared audio" broadcasts one LE Audio stream to two accessories **[DOC]**, which delegates
    synchronization to the standard.
  - Whether a WASAPI client can read an LE Audio endpoint's presentation delay is undocumented. That is open
    question Q4.

### 3.4 The capture side

Loopback capture packets carry `pu64DevicePosition` and `pu64QPCPosition` for the first frame, plus
`AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY` for glitch detection on Windows 7 and later **[DOC]**. This gives:
- the capture clock rate, measured against QPC, and
- a capture QPC timestamp for each frame, which anchors the shared timeline.

Owner of capture details: `AUDIO-CAPTURE.md`.

## 4. Shared timeline and drift

### 4.1 Timeline model [PROP]

- Every frame of the canonical stream gets a sequence index `k` and a capture timestamp
  `t_cap(k) = qpc_first + (k − k_first)/r_cap`. Here `r_cap` is the capture clock rate estimated against QPC, not the
  nominal rate.
- For output *i*, define the **target presentation time** `t_out,i(k) = t_cap(k) + T`. T is a single global latency
  budget chosen by the alignment step (§5).
- Each output estimates its **software-visible presentation time** for the frame it is writing now:
  `t_vis,i(k) = qpc_now + (W_i − P_i(qpc_now))/r_i`. W_i is frames written, P_i is the extrapolated device position,
  and r_i is the device rate against QPC. Extrapolation from `(p, qpc)` is explicitly sanctioned by the docs **[DOC]**.
- The **acoustic** presentation time is `t_ac,i = t_vis,i + H_i`. H_i is the hidden latency: Bluetooth path, DSP, DAC,
  amplifier, air. H_i comes only from calibration: manual (§6.1) or a microphone (§6.2).
- Control objective: `e_i = t_ac,i(k) − t_out,i(k) → 0` for all i, with `e_i` changing smoothly.

### 4.2 Estimating device rates (drift) [PROP] / [HYP]

- **Method A, position against QPC (preferred).**
  - Sample `GetPosition` every pass and feed `(qpc, p/f)` pairs into a DLL or a windowed linear regression.
  - The slope gives r_i / f_nominal, and drift in ppm is `(slope − 1)·10⁶`.
  - Do the same for capture packets.
  - The relative drift of output *i* to capture is what the resampler must correct.
- **Method B, buffer-fill trend (fallback).** Regress Sonicast's ring-buffer fill over minutes. It is noisier, because
  fill jumps by whole periods **[DOC]** (Adriaensen 2012). Use it only to cross-check, or for fake sinks in tests.
- **Expected magnitude.** Tens of ppm per device is plausible (PC crystal tolerance ±30 to 50 ppm **[DOC]**, but for
  PC timers; for audio clocks it is **[HW]**). Bluetooth and USB adaptive or asynchronous modes may behave
  differently **[HW]**.
  - A device's relationship to QPC might also not be linear over hours, because of temperature **[DOC]**: crystal
    stability varies with temperature.
- **QPC noise.** Callback wake-up jitter is large compared with frame time. `GetPosition` returns a timestamp taken
  when the device read the position, not when Sonicast woke up **[DOC]**, which reduces scheduling jitter. Residual
  noise must be filtered **[HYP]**.

### 4.3 Adaptive resampling and the controller [PROP]

- **Structure** (after Adriaensen 2012 **[DOC]**, adapted):
  1. Compute the delay error `e = [k_cap − k_out] + d_frac + d_res − τ`. The integer terms use exact integer
     arithmetic. d_frac is the interpolated fractional position. d_res is the resampler's internal delay (the
     "inpdist"). τ is the target.
  2. Apply a second-order low-pass prefilter at about 20 times the loop bandwidth.
  3. Use a second-order (PI-type) loop filter to produce the ratio correction.
  4. Smooth the ratio before applying it.
- **Initial lock.** Remove the first measured error in one step, by skipping or inserting N frames before audio starts
  or while it is muted. Then run a wider loop bandwidth for the first few seconds, and narrow it afterwards. This
  mirrors zita-a2j/j2a: about 4 s wide, then about 0.05 Hz **[DOC]** for that implementation. Sonicast's values are
  **TBD by measurement**.
- **Ratio limits.** Clamp to ±(observed drift + margin), for example a few hundred ppm (**estimated**, from the crystal
  figures above). Report a fault if the controller saturates, because that indicates a wrong nominal rate or a broken
  clock.
- **Why not drop or insert samples.** It produces audible discontinuities. Adriaensen calls such an approach "not
  acceptable" **[DOC]**. Keep it only as an emergency recovery after an underrun or overrun.
- **Why the bandwidth must be very low.** High-frequency ratio modulation is effectively sampling jitter. It "may lead
  to parasitic signals, noise or distortion" **[DOC]** (Adriaensen 2012). A low bandwidth trades slow convergence for
  purity, which fits multi-hour playback.

**Resampler options (decision O-004; licences and maturity in `LIBRARY-EVALUATION.md`)**

| Option | Variable ratio? | Notes | Status |
|---|---|---|---|
| App-side windowed-sinc or polyphase, custom C# | Yes, by design | Fully testable and deterministic. CPU cost scales with taps (`PERFORMANCE-AND-SCALABILITY.md` §4). Must expose its internal delay to the controller. | **[PROP]** preferred for testability |
| `IAudioClockAdjustment::SetSampleRate` (engine-side, render only, shared mode) | Yes | Range undocumented. Not callable from a real-time thread. Quality undocumented. Cheapest to implement. | **[DOC]** API exists; suitability **[HYP]** |
| Media Foundation Audio Resampler DSP | Not documented. The ratio follows the input and output media types. | Quality settable through `SetHalfFilterLength` or `MFPKEY_WMRESAMP_FILTERQUALITY`, default 30 **[DOC]**. Good for static rate or channel conversion. | Static conversion only, **[HYP]** |
| libsamplerate (BSD-2-Clause, 0.2.2) | Library supports varying ratios (needs confirmation) | Native dependency, so it needs approval | **[DOC]** licence; ratio support unverified |
| `AUTOCONVERTPCM` (+ `SRC_DEFAULT_QUALITY`) | No (format conversion only) | Engine inserts a matrixer and SRC to the mix format **[DOC]**. Useful for fixed format mismatch, not for drift. | **[DOC]** |

### 4.4 Buffer occupancy, underrun and overrun [PROP]

- One canonical ring holds the captured frames. Each output has a read cursor, and its delay is the cursor's lag. See
  `PERFORMANCE-AND-SCALABILITY.md` §5 for memory.
- Reading the cursor gives the controller the integer frame count. The fractional part comes from the resampler state.
- **Underrun** (output cursor reaches the write head, or WASAPI padding reaches 0 before refill):
  1. Write silence.
  2. Increment `underrunCount`.
  3. Mark the output "re-locking" and re-run the initial lock with the existing ratio estimate, which converges fast
     **[DOC]** (Adriaensen: "the previous resample rate correction can be reused").
- **Overrun** (the writer would overwrite unread frames of a lagging output):
  1. Advance that output's cursor, which drops frames for that output only.
  2. Increment `overrunCount` and re-lock. This keeps failures isolated per output.
- Track WASAPI render padding as a separate health metric (`minPaddingFrames` per window), because it signals
  scheduling stress before an audible glitch.

## 5. Alignment

### 5.1 Delay to the slowest [PROP]

1. Per output, the **minimum achievable latency** is
   `L_min,i = capture-to-ring + ring/resampler headroom + WASAPI queue + H_i`.
2. Choose `T = max_i(L_min,i) + margin`.
3. Then the added delay is `D_i = T − L_min,i ≥ 0`, and faster outputs get larger D_i.
4. Add a user offset per output (signed ms) on top. It changes T only if it makes some D_i negative.

### 5.2 Trade-off with end-to-end latency [DOC] + [PROP]

- T applies to everything Sonicast outputs. For video on the PC this is A/V offset with sound late.
  - ITU-R BT.1359-1 (1998, in force): detectability about +45/−125 ms, acceptability about +90/−185 ms **[DOC]**.
    Positive means sound early.
  - Applicability: this is for broadcast TV viewers. It is indicative for desktop video, not a Sonicast requirement.
  - EBU R37 limits of +40/−60 ms are reported by secondary sources only. The EBU page was not opened in full, so this
    is low confidence.
- Recommendation: offer a **latency policy** setting.
  - "Sync all" delays to the slowest output.
  - "Lowest latency" applies no alignment delay and lets the outputs flam.
  - "Exclude slow output" lets the user leave a Bluetooth output unaligned so that wired outputs stay low-latency.
  - Show the resulting T as an **estimated** value until calibrated.

### 5.3 Smooth changes of T or D_i [PROP]

Change delays by slewing the resampler ratio, for example at ≤ 0.5 % rate offset (**estimated** to be inaudible as a
pitch change for most content; **[HYP]**, needs listening tests). Alternatively, use a short mute and crossfade.
Never jump the read cursor while audible.

### 5.4 The native source endpoint (uncontrollable) [PROP]

The loopback-captured endpoint plays the mix natively with latency `L_src` (engine, driver, hidden). Sonicast cannot
delay it. Sonicast's outputs receive the data only after capture, so in the software-visible part they are
structurally later than the source **[HYP]**. Cases:

| Case | Can the outputs align with the source? | Policy |
|---|---|---|
| Source is inaudible (unused physical output, user-muted hardware, or a non-target endpoint, see `FEEDBACK-PREVENTION.md`) | Not needed | Full "delay to slowest" alignment among Sonicast outputs. **Recommended configuration.** |
| Source is a slow endpoint, for example Bluetooth | Yes, for any output with `L_min,i ≤ L_src(acoustic)` | Treat the source as the reference: `T = L_src` and delay the faster outputs to match. L_src needs acoustic calibration. |
| Source is a fast wired endpoint | Generally no: outputs lag by at least capture period + buffer + render path | Warn in the UI ("source plays early by about X ms, estimated"). Suggest muting the source, or using it as "lowest latency" only. |

Whether endpoint volume or mute on the source affects loopback content is open question Q6. It belongs to
`AUDIO-CAPTURE.md` and `FEEDBACK-PREVENTION.md`.

## 6. Calibration

### 6.1 Manual (MVP) [PROP]

- A per-output offset slider in ms, with fine steps (for example 1 ms) and a numeric entry.
- Test signal: a periodic click or short burst played **simultaneously** on all outputs, so that misalignment is heard
  as a flam or echo. Add an "isolate" mode that alternates outputs.
- Store the offsets per endpoint ID. Label the result "user-calibrated (subjective)", never "measured".

### 6.2 Automatic acoustic (advanced) [PROP]

1. Use a microphone at the listening position: a USB or analog microphone, **never** a Bluetooth headset microphone,
   because of the HFP switch **[DOC]**.
2. Play a known excitation on one output at a time:
   - an exponential sweep (Farina, AES 108th Convention 2000, preprint 5093) **[DOC]**, which separates harmonic
     distortion from the linear impulse response, or
   - an MLS (Rife and Vanderkooy, JAES 37(6), 1989) **[DOC]**.
3. Record the capture with its QPC packet timestamps.
4. Estimate arrival time by deconvolution or cross-correlation. GCC weighting (Knapp and Carter 1976, IEEE TASSP
   24(4):320–327, doi:10.1109/TASSP.1976.1162830) **[DOC]** gives robustness in rooms. Take the first significant
   peak, the direct path, not the maximum.
5. Then `H_i ≈ t_arrival,i − t_vis,i(excitation start) − L_mic`. L_mic, the microphone capture latency, is unknown but
   common to all outputs. **Inter-output differences cancel it** **[HYP]**, provided L_mic is constant across
   measurements. Check this by repeating the measurement and reporting the spread.
6. **Clock drift** between microphone and output corrupts long sweeps (Bryan, Kolar and Abel, AES 129th Convention
   2010) **[DOC]**. Use short excitations, or estimate and compensate drift as they propose.
7. **Geometry.** Alignment is exact only at the microphone position. Each metre of path difference adds about 2.9 ms
   (**estimated** from c ≈ 343 m/s; physics, not measured here). Adriaensen notes that 1 sample at 48 kHz is about
   7 mm in air **[DOC]**.
8. **Headphones** need the microphone at the earcup. The UI must guide this.
9. Report the median and spread over K repetitions, for example K = 5. Label the result "measured (acoustic, n = K,
   microphone model, position)".

### 6.3 Re-sync after lifecycle events [PROP]

| Event | Action |
|---|---|
| Endpoint reconnect (same ID) | Restore the stored H_i and offset, mark it "unverified", re-lock the drift loop, offer quick recalibration. A Bluetooth codec may differ after reconnect, so H_i may change **[HW]**. |
| Bluetooth profile switch (A2DP to HFP) | Treat as a format and latency change: rebuild the output pipeline and warn. |
| Engine period change by another app | Re-read the periods and re-estimate L_min,i. T may change. |
| Endpoint added | Compute its L_min. If it is slower than T, either raise T (slewed) or leave it unaligned, according to the policy. |
| Endpoint removed | Optionally lower T (slewed). Keep T if the user pinned it. |
| Default-device or source change | Full re-plan. Owner: `DEVICE-LIFECYCLE.md`. |

## 7. Pairwise considerations

| Pair | Dominant uncertainty | Sync expectation (qualitative) | Notes |
|---|---|---|---|
| Bluetooth ↔ Bluetooth | Two hidden H_i that depend on codec and headset. Independent radio scheduling on one adapter **[HW]**. | Hardest. Needs acoustic calibration per device and codec. | Capacity and stutter: `BLUETOOTH-SCALABILITY.md`. LE Audio broadcast (Windows Shared audio) is a standards-based alternative for two LE devices. |
| AUX ↔ AUX (two analog endpoints) | If both are on the same HD Audio codec they may share a clock **[HW]**, so drift may be near 0. Small H. | Easiest. API-visible latency is likely close to acoustic latency **[HYP]**. | `MULTI-AUX.md` covers whether separate endpoints exist. |
| USB ↔ USB | Separate device clocks (asynchronous or adaptive USB modes **[HW]**). DSP in USB speakers or headsets. | Moderate. Drift correction needed. | `USB-AND-MIXED-DEVICES.md` |
| Bluetooth ↔ AUX | Large hidden Bluetooth latency against small wired latency, so a large D for AUX | Feasible after calibration, at the cost of high T | Typical "headphones + speakers" case |
| Bluetooth ↔ USB | As above, plus USB DSP | As above | |
| AUX ↔ USB | Independent clocks, modest H | Moderate | |
| HDMI/DP ↔ Bluetooth | The display or receiver may add its own audio processing or lip-sync delay **[HW]**, invisible to software | Needs acoustic calibration. The display's processing modes may change H. | |
| Arbitrary N | T is set by the slowest output. Every additional output adds a drift loop and a calibration item. | Scales linearly in effort. Robustness depends on per-output isolation. | |

## 8. Practical sync objectives (staged; no invented thresholds)

Objectives are stated qualitatively, with a defined measurement. Numeric pass criteria are **set only after baseline
measurements** (see `ACADEMIC-POTENTIAL.md` §7 for the method).

| Stage | Objective | How it is measured |
|---|---|---|
| **MVP** | (a) Per-output manual offset applied sample-accurately in software. (b) Drift correction keeps the software-visible relative offset (`t_vis,i − t_vis,j` minus intended) **bounded and non-accumulating** over ≥ 2 h. (c) Zero allocations and no blocking on audio threads. (d) Underruns and overruns counted and isolated per output. | (b) is logged from `GetPosition`/QPC: report the drift estimate in ppm and the residual offset in ms (p50/p99) per output. Acoustic spot checks per §6.2 with a microphone, labelled with method and n. |
| **Advanced desktop release** | (a) Automatic acoustic calibration (§6.2) with a reported spread. (b) Re-sync after reconnect without user action, flagged "unverified" until re-measured. (c) Latency policy options (§5.2). | Acoustic inter-output offset at the listening position, with repeated trials. Number of re-lock events per hour. Time to re-lock. |
| **Research implementation** | Continuous or online estimation of hidden latency, and comparison of controllers and resamplers across transports | See `ACADEMIC-POTENTIAL.md` |

**Perceptual references, for interpretation only:**
- Precedence or echo thresholds: about 5 to 10 ms for clicks and about 30 ms for speech at equal level (Moulin and
  Corteel 2022, citing Litovsky et al. 1999, JASA 106(4):1633–1654, doi:10.1121/1.427914). Up to about 40 ms for
  complex sounds was reported by Wallach, Newman and Rosenzweig (1949, Am. J. Psych. 62:315–336); we saw this only
  via secondary sources.
- Comb-filter coloration: delay-, material- and geometry-dependent, with "no universal coloration-free delay range"
  (Moulin and Corteel 2022).
- Applicability: these are lab results for loudspeakers. Headphone-plus-speaker mixes and listeners in different
  rooms differ. **None of these is adopted as a Sonicast pass threshold.**

## 9. Risks and mitigations

| Risk | Impact | Mitigation |
|---|---|---|
| `GetPosition` is inaccurate or coarse on some drivers, or its Bluetooth meaning is unclear | Drift and latency estimates are biased | Cross-check against the buffer-fill trend. Calibrate H_i acoustically. Log the per-driver position step size. |
| Hidden Bluetooth latency changes with codec, reconnect or interference | Silent misalignment | Re-sync triggers. Show "unverified" status. Offer quick recalibration. |
| Controller instability or audible modulation | Artifacts | Low loop bandwidth, prefiltering, ratio clamps. Deterministic tests with fake clocks (±ppm, jitter). |
| The native source is audible and fast | It cannot be aligned | Policy and UI warning. Recommend an inaudible source endpoint. |
| High T hurts video lip-sync | User complaints | Latency policy. Show T. Allow excluding slow outputs. |
| GC pauses suspend audio threads | Underruns | Zero-alloc path and enough headroom. See `PERFORMANCE-AND-SCALABILITY.md` §6. |
| Another app changes the engine period | Latency jump | Listen for changes and re-plan. |

## 10. Recommendation and confidence

> **Note (post-review):** the drift-correction actuator choice below is **superseded by D-016** — Phase 02 only measures drift; Phase 04 chooses between `IAudioClockAdjustment` (RATEADJUST) and the custom resampler by experiment.

- **MVP (confidence: medium-high).**
  - QPC timeline from capture packet timestamps and render `GetPosition`.
  - A custom variable-ratio resampler driven by a DLL-filtered, low-bandwidth second-order controller (Adriaensen
    pattern).
  - "Delay to slowest" through ring-cursor lag.
  - Manual per-output offsets with a click or burst test signal.
  - A latency policy setting.
  - Recommend an inaudible source endpoint.
  - Evaluate `IAudioClockAdjustment` in the Phase 02 proof of concept as a cheaper alternative. Keep it only if its
    range and quality are measured to be adequate.
- **Later (confidence: medium).** Automatic microphone calibration (sweep or MLS + GCC), reconnect re-sync, LE Audio
  presentation-delay investigation.
- **Never** present API-derived latency as acoustic latency.

## 11. Open questions and experiments

| # | Question | Experiment |
|---|---|---|
| Q1 | Does `GetPosition` on A2DP endpoints include codec, air and headset buffering? | Acoustic arrival time minus `t_vis` per device, n ≥ 10. Compare with a wired endpoint. **PENDING HARDWARE VERIFICATION** |
| Q2 | Measured drift (ppm) per device class and its stability over 2 h or more | Log `GetPosition`/QPC and capture timestamps. Regress in 1 min windows. |
| Q3 | `SetSampleRate`: accepted range, granularity, artifacts | Sweep the rate in steps until `E_INVALIDARG`. Analyse a 1 kHz sine for phase and spurs (the zita method). |
| Q4 | Can LE Audio presentation delay be observed from user mode? | Inspect endpoint properties on LE Audio hardware |
| Q5 | Does H_i change after a Bluetooth reconnect or a codec change? | Repeated calibration across reconnects |
| Q6 | Is loopback capture taken before or after endpoint volume and mute? | Owner: `AUDIO-CAPTURE.md` |
| Q7 | Microphone capture latency stability across runs (it cancels only if constant) | K repeated sweeps. Report the spread. |
| Q8 | Audibility of delay slewing at the proposed rate | Listening test |

## 12. Sources

Microsoft Learn (accessed 2026-12-12; "updated" dates as shown on each page):
- IAudioClock::GetPosition (updated 2024-02-22): https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclock-getposition
- IAudioClock2::GetDevicePosition (2024-02-22): https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclock2-getdeviceposition
- IAudioClient::GetStreamLatency (2025-09-05): https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-getstreamlatency
- IAudioClient::Initialize (2025-09-05): https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-initialize
- IAudioClient::GetCurrentPadding (2025-09-05): https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-getcurrentpadding
- IAudioCaptureClient::GetBuffer (2025-09-05): https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudiocaptureclient-getbuffer
- IAudioClockAdjustment::SetSampleRate (2024-02-22): https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclockadjustment-setsamplerate
- AUDCLNT_STREAMFLAGS_XXX (2025-09-03): https://learn.microsoft.com/en-us/windows/win32/coreaudio/audclnt-streamflags-xxx-constants
- Low Latency Audio (2025-03-26): https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/low-latency-audio
- KSPROPERTY_RTAUDIO_HWLATENCY (2023-03-15): https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/ksproperty-rtaudio-hwlatency
- KSPROPERTY_AUDIO_LATENCY: https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/ksproperty-audio-latency
- Acquiring high-resolution time stamps (2025-12-13): https://learn.microsoft.com/en-us/windows/win32/sysinfo/acquiring-high-resolution-time-stamps
- Bluetooth Classic Audio (2025-07-18): https://learn.microsoft.com/windows-hardware/drivers/bluetooth/bluetooth-classic-audio
- Bluetooth LE Audio (2025-08-27): https://learn.microsoft.com/en-us/windows-hardware/drivers/bluetooth/bluetooth-low-energy-audio
- Audio Resampler DSP (2021-06-30): https://learn.microsoft.com/en-us/windows/win32/medfound/audioresampler
- Microsoft Q&A, Bluetooth delay report (anecdotal): https://learn.microsoft.com/en-us/answers/a/6803799

Papers and standards:
- F. Adriaensen, "Controlling adaptive resampling", Linux Audio Conference 2012: https://kokkinizita.linuxaudio.org/papers/adapt-resamp.pdf (text read in full)
- F. Adriaensen, "Using a DLL to filter time", 2005: https://kokkinizita.linuxaudio.org/papers/usingdll.pdf (listed; not opened)
- zita-ajbridge quick guide: https://kokkinizita.linuxaudio.org/linuxaudio/zita-ajbridge-doc/quickguide.html
- ITU-R BT.1359-1 (11/1998, in force): https://www.itu.int/rec/R-REC-BT.1359/en ; PDF: https://www.itu.int/dms_pubrec/itu-r/rec/bt/R-REC-BT.1359-1-199811-I!!PDF-E.pdf (values via search extract of the PDF)
- EBU R37 page: https://tech.ebu.ch/publications/r037 (values not confirmed from the primary source)
- R. Y. Litovsky, H. S. Colburn, W. A. Yost, S. J. Guzman, "The precedence effect", JASA 106(4):1633–1654, 1999, doi:10.1121/1.427914
- H. Wallach, E. B. Newman, M. R. Rosenzweig, "The precedence effect in sound localization", Am. J. Psychol. 62:315–336, 1949 (secondary citation)
- S. Moulin, E. Corteel, "Spectral and spatial perceptions of comb-filtering for sound reinforcement applications", AES 152nd Convention, paper 10551, 2022: https://www.l-acoustics.com/wp-content/uploads/2022/07/AES152_Moulin-22-comb-filtering-HF.pdf (text read)
- A. Farina, "Simultaneous measurement of impulse response and distortion with a swept-sine technique", AES 108th Convention, preprint 5093, 2000: https://aes2.org/publications/elibrary-page/?id=10211
- D. D. Rife, J. Vanderkooy, "Transfer-function measurement with maximum-length sequences", JAES 37(6):419–444, 1989: https://www.aes.org/e-lib/browse.cfm?elib=6086
- C. Knapp, G. C. Carter, "The generalized correlation method for estimation of time delay", IEEE TASSP 24(4):320–327, 1976, doi:10.1109/TASSP.1976.1162830
- N. J. Bryan, M. A. Kolar, J. S. Abel, "Impulse response measurements in the presence of clock drift", AES 129th Convention, 2010: https://ccrma.stanford.edu/groups/chavin/publications/AES129_ClockDrift.pdf (text read)

Bluetooth delay reporting (implementation evidence):
- AOSP, "Uprev to AVDTP 1.3 and implement AVDTP delay reports": https://android.googlesource.com/platform/packages/modules/Bluetooth/+/82fc8edc52
- BlueZ patch (2024): https://patchwork.kernel.org/project/bluetooth/patch/20241026191434.556716-2-arkadiusz.bokowy@gmail.com
- Bluetooth SIG, Introducing Bluetooth LE Audio (book): https://www.bluetooth.com/wp-content/uploads/2022/01/Introducing-Bluetooth-LE-Audio-book.pdf (not read in full)
