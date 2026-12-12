# AV-SYNC: audio-to-video vs audio-to-audio

> Phase 04 research. Labels: **[DOC]**, **[SRC]**, **[COMMUNITY]**, **[HYP]**, **[PHYS]**. Audio-to-audio alignment is in [SYNCHRONIZATION.md](SYNCHRONIZATION.md); native vs copy in [FEEDBACK-PREVENTION.md](FEEDBACK-PREVENTION.md); managed routing in [MANAGED-MODE.md](MANAGED-MODE.md).

## 1. Question / scope

Sonicast aligns *audio streams to each other*. Video has no such alignment hook. What happens to lip sync when an app renders to endpoint A while Sonicast re-renders to a (Bluetooth) endpoint, and what can honestly be offered?

## 2. Summary

- Two different problems: **audio-to-audio** (relative delay between speakers; Sonicast can fix by delaying earlier endpoints) vs **audio-to-video** (needs the video presentation or the audio start time to move; Sonicast controls neither) [HYP, derived].
- Players schedule video frames against the audio clock using the audio device's reported latency/delay. Chromium's WASAPI output computes a delay from frames written minus played and a QPC-stamped position [SRC, S1, S2: via code-review snapshots]. So a player *compensates only for what the OS reports for its own endpoint*.
- When the app plays natively to A and Sonicast re-renders to Bluetooth, the player knows nothing about Sonicast's capture + ring + resampler + BT path; the copy is late relative to video by (Sonicast pipeline + BT transport) [HYP]. The player is not wrong; it is uninformed.
- Local players expose an audio offset (mpv `--audio-delay`: positive delays audio [DOC, S3]; VLC "Audio track synchronization": positive delays audio per third-party guides, official wording not verified [COMMUNITY, S4]). Sonicast can *report* the offset to apply.
- If Sonicast instead makes the BT endpoint the player's own device (Managed Mode, player -> Sonicast -> all endpoints), the player's reported latency still excludes the downstream hop [HYP]; the same manual offset is needed.
- Double-compensation risk: if the user sets a player offset *and* Sonicast also advances/delays audio for A/V, the two stack. Sonicast must expose one clearly signed number and never apply it silently.
- Browser extension: delaying A/V playback is possible only by delaying *video presentation* of the page or playing audio via WebAudio with a lead; DRM/EME and MSE make it fragile. Verdict: separate component, high effort, low confidence.
- Live/interactive (games, calls): adding delay to fix A/V *adds* latency; cannot be solved without hurting interactivity.

## 3. Detailed findings

### 3.1 How players derive sync from device latency
- Chromium Windows low-latency output: delay computed from frames written minus frames played, converted by sample rate; later versions combine with a QPC-stamped `GetPosition`, and fall back to zero delay with the current time when unavailable [SRC, S1, S2 (historical patches; current master file not read this session)]. The media pipeline uses this to schedule video relative to the audio clock [SRC for Chromium media renderer, S5: UNVERIFIED, not read].
- Mozilla: a bug thread notes `IAudioClock` alone is not enough because delay becomes unpredictable on device switch/stream reset [COMMUNITY, S6].
- YouTube/web players use `<video>`/MSE and inherit the browser's audio-clock-based sync [HYP]; no page-level API exposes output latency except `AudioContext.outputLatency`, which reports the browser's estimate for its endpoint [DOC, S7 UNVERIFIED].
- Implication: the reported latency covers the OS stream to the endpoint the browser opened, not Bluetooth codec/transport nor Sonicast's second hop [HYP, consistent with LOW-LATENCY-WASAPI 3.5].

### 3.2 Scenario: native A + Sonicast copy to BT
Let the video be presented at t0 and synchronised to A (the player's endpoint). The copy on BT is heard at t0 + L_cap + L_sonicast + L_bt (minus nothing). Video appears early relative to the BT sound by that amount. The Sonicast *Synchronized* mode delays the other endpoints to match the slowest, which makes things worse for video; only a mode that gives the *smallest total* path helps (SyncMode.VideoSync / LowLatency in the contracts) [HYP].
Required result: A/V offset = (Sonicast pipeline + OS stream + calibrated BT output) - (what the player already compensated). If the player does not compensate for A, offset = full path latency of the listened endpoint.

### 3.3 Double-compensation
- Case 1: player has a user audio offset X; Sonicast also reports offset Y: user must apply Y relative to the *current* value, not replace it. Present Y as "additional" delta [policy].
- Case 2: player auto-compensates using its endpoint's reported latency when the endpoint is Sonicast's virtual/managed device (if one exists): then Sonicast must not also report that part. With only a native endpoint this does not occur.
- Case 3: Sonicast delays the native A copy too (Managed Mode) while the player also compensates for A's reported latency: only the player's own device's latency is compensated, so no double (HYP) [PHYS].

### 3.4 Local players: audio offset documentation and signs
| Player | Control | Sign | Source |
|---|---|---|---|
| mpv | `--audio-delay=<sec>`; keys Ctrl+ / Ctrl- change by 0.1 s | "positive values delay the audio and negative values delay the video" (as summarised from the man page) [DOC] | S3 |
| VLC | Tools > Track Synchronization > "Audio track synchronization" | positive = audio delayed, negative = audio earlier per third-party guides; resets per file unless set in Preferences [COMMUNITY] | S4, S8 |
| MPC-HC | "Audio Delay" in Options > Playback / hotkeys, ms [UNVERIFIED, not fetched] | UNVERIFIED | S9 |
Convention for Sonicast's reported A/V offset (Phase 04 contract): positive = audio is late by that much, so the player must set an **audio advance** (negative delay in the players above) or delay video. Display both plainly: "audio is late by N ms; set audio delay to -N ms (mpv/VLC)". [policy; sign mapping from S3 and S4 conventions]. VLC sign must be confirmed by test [PHYS].

### 3.5 Browser extension feasibility (HTML5 video)
- Changing `currentTime` shifts the whole media position, audio and video together; it cannot offset audio against video [HYP, DOM semantics].
- Delaying audio: route the media element through WebAudio (`createMediaElementSource` -> `DelayNode`) and play it from there; audio goes late, video unchanged. Works for non-DRM same-origin or CORS-enabled media; for cross-origin without CORS the node outputs silence [DOC, S10 MDN UNVERIFIED]. MSE streams are element-based, so this applies.
- Advancing audio (what BT needs to hide *its* lag) is the reverse and impossible without delaying video: need to delay video presentation, e.g. render frames to a canvas via `requestVideoFrameCallback`/WebCodecs with a queue [S11 UNVERIFIED]. For EME/DRM the decoded frames are not accessible, so canvas/WebCodecs fail; and audio routing to WebAudio is blocked for protected content [DOC, EME spec S12 UNVERIFIED].
- Verdict: feasible for DRM-free HTML5 video in an extension as "extra audio delay" only (when video is the late party); impractical for Netflix/YouTube DRM and for advancing audio. High complexity, per-site fragility. Not a Phase 04 deliverable.

### 3.6 Live/interactive
Games, calls, and music monitoring cannot be A/V synchronised by delay because any delay on the audio adds to the latency the user perceives against input and sight. Honest option: lowest-latency mode, no compensation [HYP].

## 4. Risks and mitigations
| Risk | Mitigation |
|---|---|
| Offset presented as exact when BT latency unknown | Evidence label per component; Calibrated only after user calibration |
| Sign confusion | Print the player-specific instruction; use test clip (see ACOUSTIC-CALIBRATION) |
| Player auto-compensation changes behaviour per player/version | Document "set manual offset to 0 first" in calibration steps |
| Users expect streaming sites to sync | State plainly: needs separate component |

## 5. Recommendation and confidence

Offer now: the reported A/V offset (VideoSync mode) as an advisory figure with evidence label, plus a measurable procedure (ACOUSTIC-CALIBRATION) to confirm it for players with an audio offset. Do not apply any change to video or players. Separate component: browser extension for DRM-free video (audio delay only) or a loopback-aware video player; defer. Confidence: medium on the framing, low on exact player behaviours until tested.

## 6. Open questions requiring hardware experiments
- Does mpv/VLC/browser compensate for the BT endpoint's reported latency when they render directly to BT (baseline)? Measure lip sync with the click/flash clip.
- Residual A/V error with native A + Sonicast copy to BT; compare with the computed offset.
- VLC and MPC-HC sign confirmation with a test clip.

## 7. Sources (accessed 2026-12-12)
- S1 Chromium code review 2101303004 (audio delay computation). https://codereview.chromium.org/2101303004/patch/220001/230048
- S2 Chromium `audio_low_latency_output_win.cc`. https://chromium.googlesource.com/chromium/src/media/+/master/audio/win/audio_low_latency_output_win.cc (listed, not read)
- S3 mpv manual, `--audio-delay`. https://man.archlinux.org/man/mpv.1 (read) and https://mpv.io/manual/stable/
- S4 VLC forum, track synchronization. https://forum.videolan.org/viewtopic.php?p=368663 ; guide https://www.stellarinfo.com/blog/fix-audio-video-delay-in-vlc-media-player
- S5 Chromium media renderer. https://source.chromium.org/chromium/chromium/src/+/main:media/renderers/audio_renderer_impl.cc (UNVERIFIED)
- S6 Mozilla bug 1136360. https://bugzilla.mozilla.org/show_bug.cgi?id=1136360
- S7 MDN AudioContext.outputLatency. https://developer.mozilla.org/en-US/docs/Web/API/AudioContext/outputLatency (UNVERIFIED)
- S8 VLC help. https://vlchelp.com/?p=195
- S9 MPC-HC. https://github.com/clsid2/mpc-hc (UNVERIFIED)
- S10 MDN createMediaElementSource. https://developer.mozilla.org/en-US/docs/Web/API/AudioContext/createMediaElementSource (UNVERIFIED)
- S11 requestVideoFrameCallback. https://developer.mozilla.org/en-US/docs/Web/API/HTMLVideoElement/requestVideoFrameCallback (UNVERIFIED)
- S12 EME. https://www.w3.org/TR/encrypted-media/ (UNVERIFIED)
