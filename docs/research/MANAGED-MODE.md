# MANAGED-MODE: making the native playback path delayable

> Phase 04 research. Labels: **[DOC]**, **[SRC]**, **[COMMUNITY]**, **[HYP]**, **[PHYS]** needs physical test. Builds on [AUDIO-CAPTURE.md](AUDIO-CAPTURE.md) and [FEEDBACK-PREVENTION.md](FEEDBACK-PREVENTION.md) (native vs copy, doubling); not repeated.

## 1. Question / scope

In Mirror Mode an app plays natively to endpoint A and Sonicast re-renders a copy elsewhere. The native path cannot be delayed by Sonicast, so every other endpoint has a latency floor (FEEDBACK-PREVENTION 3.3). Managed Mode means: the app's audio reaches **only** Sonicast, which then renders to all endpoints, including A, with full delay control. What driverless options exist, and what is the safest?

## 2. Summary

- The cleanest driverless result needs the app audio to be *silent natively*. Windows offers no documented user-mode API to mute one app's native output while keeping it capturable [HYP, consistent with DOC below].
- Option set: (1) route app to an isolated endpoint, (2) process loopback INCLUDE of that app plus silencing native output, (3) virtual endpoint/driver. Only (3) gives a silent, general source, at a driver cost.
- Per-app output routing in Windows Settings exists, but programmatic control uses an **undocumented** interface (section 3.1).
- Process loopback INCLUDE is documented for capturing one process tree [DOC, S1]. It does **not** by itself silence the app. Whether capture happens before or after the app's session volume is **not documented**; section 3.4 gives a precise test.
- Driver route (virtual device/SysVAD-derived) is incompatible with the project's user-mode constraint unless Phase 01's "driver only if insufficient" clause is invoked; signing and distribution costs are large [DOC, S6, S7].
- Recommended driverless Managed Mode: "Isolated source endpoint" workflow: the user sends chosen apps to an endpoint Sonicast does not render to, and Sonicast captures it (endpoint loopback of that endpoint, or process loopback INCLUDE of the app) while that endpoint stays silent (muted/zero-volume; capture is pre-endpoint-volume per community report). Needs a physical test before shipping.

## 3. Detailed findings

### 3.1 Windows routing (default device, per-app preference)
- Setting the default render device is documented in the sense that users do it in Settings; programmatic default switching uses undocumented `IPolicyConfig` (used by SoundSwitch/others) [COMMUNITY; EarTrumpet/SoundSwitch repos S2, S3]. Sonicast rule R6 forbids changing defaults itself (FEEDBACK-PREVENTION).
- Settings > System > Sound > Volume mixer ("App volume and device preferences") lets the user choose output device per app; Microsoft documents it as a user feature [DOC, S4: UNVERIFIED page text, not fetched this session].
- The programmatic equivalent used by EarTrumpet and similar tools is an **undocumented** audio policy configuration COM/WinRT interface (`IAudioPolicyConfig`/`IAudioPolicyConfigFactory`, names vary by build) that edits the per-app preference store [COMMUNITY, S2]. Risks: interface IIDs differ between Windows builds, can break after updates, no support from Microsoft, anti-cheat/AV may flag it [HYP]. Recommendation: **do not use**; instruct the user to set the preference by hand, optionally verify only by reading state.
- Effect: moving an app to endpoint B (an isolated, otherwise unused endpoint) makes Sonicast's loopback of B the only path of that app; B must itself be silent (see 3.2).

### 3.2 Isolated source endpoint
- Any physical endpoint can be the source: apps play to B, Sonicast loopback-captures B (documented, global mix of streams to B [DOC, S5]). B is never a target (R1). Endpoint loopback is independent of endpoint volume/mute per a commenter on the Microsoft blog [COMMUNITY, S5 as cited in AUDIO-CAPTURE 3.2]. So the user can set B's volume to 0 / mute and the capture stays full-scale (**[PHYS]**: E-CAP-5).
- Silent source needs a *real* endpoint the user will not listen to (HDMI monitor with no speakers, unused jack with nothing plugged in, a dummy endpoint). Unplugged jack endpoints may be disabled/unavailable [HYP].
- This is the same as the "dedicated routing endpoint" in AUDIO-CAPTURE 3.4; the new point here is pairing it with per-app routing so only chosen apps are managed.

### 3.3 Process loopback INCLUDE
- `PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE`: "Render streams from the specified process and its child processes are included in the activated process loopback stream" [DOC, S1]. Requires Windows 10 build 20348+ (see AUDIO-CAPTURE section 2).
- It captures *app audio regardless of which endpoint the app plays to* (scope assumption, E-CAP-1 pending). It does **not** stop the app from playing natively. So INCLUDE alone is not Managed Mode; it only gives per-app selection. To silence native output the user must still route the app to a silent endpoint (3.2) or mute somewhere that does not affect the capture.
- Multi-process apps (browsers) need the whole tree; capturing "Chrome" via the parent PID covers children [DOC, S1] but audio from a utility process spawned outside the tree is missed [HYP].

### 3.4 KEY QUESTION: is process loopback captured before or after endpoint volume/mute and app session volume?
- Endpoint volume/mute: one implementer reports process loopback is captured **before** endpoint volume, mute and format conversion [COMMUNITY, S8, cited in AUDIO-CAPTURE]; not documented by Microsoft. ALVR relies on a similar behaviour [COMMUNITY, S9].
- App session volume (`ISimpleAudioVolume`/Volume mixer slider): Microsoft's volume documentation says system software "multiplies the PCM samples in the stream by the effective volume level" for each stream [DOC, S10: from search snippet, not fetched]. That describes where the multiply happens in the engine for the stream mix; it **does not** say where the process-loopback tap sits relative to it. No documentation or source (the sample is client-side only, S1/S11) answers it. Mark **[HYP]**: session volume is applied in the per-stream path before the endpoint mix, and the loopback tap for INCLUDE likely sits at the per-stream or mix point, so it probably **sees post-session-volume** audio; only a test can tell.
- **Maintainer test plan (no system changes except sliders; all reverted):**
  1. Note current levels: endpoint master volume (Settings > Sound > the device), the Volume mixer slider of the test app (e.g. a browser playing a steady tone from a known web page or a media player on a looped sine WAV), and mute states.
  2. Run the existing Sonicast capture tool/source (process loopback INCLUDE of the app PID, or the Phase 04 ApplicationLoopback source) writing only a level meter (RMS) to the console. No file storage is required.
  3. With app slider at 100 % and endpoint at 50 %, record RMS (R0).
  4. Move the app slider to 20 %: record RMS (R1). If R1 << R0 (about -14 dB), capture is **post session volume**; if R1 == R0, **pre session volume**.
  5. Restore app slider to 100 %. Move endpoint to 10 %: record R2; mute endpoint: R3. Expected from community report: R2 == R3 == R0 (pre-endpoint).
  6. Repeat steps 3-5 using endpoint loopback (`SourceKind` endpoint) for comparison.
  7. Revert: app slider, endpoint volume, unmute, to the values noted in step 1.
  Listen for: whether the audible level changes in sync with the sliders (it should); the meter is the evidence, not the ears.
- Design consequence: if capture is pre-session-volume, a user lowering the app slider will not reduce Sonicast's output (surprising); if post, the user's slider acts as a master for all targets (also acceptable). Either way Sonicast must show which.

### 3.5 Process vs endpoint loopback
| | Process INCLUDE | Endpoint loopback |
|---|---|---|
| Scope | one app tree | all streams to one endpoint |
| Silences native? | No | No (but isolated endpoint is silent if muted) |
| Pre/post volume | unknown (3.4) | independent of endpoint volume/mute [COMMUNITY] |
| Min OS | build 20348+ [DOC] | Windows 10 1703 for event-driven [DOC] |
Combination for Managed Mode: app routed to isolated endpoint B (silent), captured by endpoint loopback (works on all supported builds). INCLUDE is an optional refinement when B hosts other sounds (system sounds), at the cost of the newer OS requirement.

### 3.6 Virtual audio endpoint (third-party cable)
- Existing virtual cables (VB-Audio and similar) are kernel drivers installed by the user; Sonicast treats them as an optional user-supplied source (AUDIO-CAPTURE 3.5). Setting the default or per-app output to the cable gives a silent source with no un-delayable copy. License/redistribution: those products are proprietary; do not bundle [UNVERIFIED].
- Per-app choose-output (3.1) can pick the cable for selected apps only.

### 3.7 Virtual audio driver (own driver)
- Base: Microsoft's SysVAD sample (virtual audio device, MS-PL as part of Windows-driver-samples) [SRC, S12; license UNVERIFIED this session].
- Requirements: kernel-mode driver, test signing for development; for distribution, Windows requires attestation or WHQL signing through the Partner Center with an EV code-signing certificate and a hardware dev account [DOC, S6, S7 not fetched: UNVERIFIED details].
- Installation: needs administrator, driver store install via INF, can fail with Secure Boot/HVCI constraints; rollback via uninstall and device removal; a driver crash is a BSOD risk [HYP; standard WDK guidance].
- Security: a signed kernel driver is a high-value attack surface and a supply-chain target; distribution invites AV friction [HYP].
- Verdict: violates the stated user-mode constraint; only consider if (1) isolated-endpoint Managed Mode proves unusable in the maintainer's tests and (2) the maintainer explicitly opts in. Out of scope for Phase 04.

### 3.8 Session volume/mute control (ISimpleAudioVolume)
- `ISimpleAudioVolume` sets master volume/mute of an audio *session*; "these interfaces do not work with exclusive-mode streams" [DOC, S10 snippet]. Mixer UI changes persist per app in Windows [DOC S10 not fetched].
- Sonicast must not use it to silence apps: it would silence our own capture if the tap is post-session-volume (3.4) and violates R6 (no volume/mute changes). [HYP/policy]

### 3.9 Linux and macOS equivalents (brief)
- Linux PipeWire/PulseAudio: create a null/combine sink, move app streams to it, with no driver; native path is naturally silent [DOC, S13 PipeWire docs; S14 PulseAudio modules].
- macOS: needs a virtual audio device (Audio Server plug-in, e.g. BlackHole/Loopback) or the user-space Audio Hijack; ScreenCaptureKit can capture app audio from macOS 13 [UNVERIFIED, S15]. Sonicast is Windows-only; listed for completeness.

## 4. Risks and mitigations
| Risk | Mitigation |
|---|---|
| App slider/endpoint mute change captured level unexpectedly | Run test plan in 3.4; show capture reference level in UI |
| User forgets to isolate app; doubling returns | UI checks: warn if the captured endpoint is also the system default and not silent [HYP] |
| Per-app routing API breaks | Use manual instructions, no undocumented API |
| Silent endpoint not available | Offer virtual cable guide |
| Protected content yields silence | Known limit (AUDIO-CAPTURE 3.7) |

## 5. Recommendation and confidence

Safest driverless Managed Mode: **user-configured isolated endpoint** ("Managed source endpoint"): the maintainer/user routes chosen apps to endpoint B with the Windows per-app setting (manual, no undocumented API); B is a real endpoint that is not audible; Sonicast endpoint-loopbacks B and renders to every other endpoint including the former native one, all delay-aligned. Optional refinement: INCLUDE capture of one app on top. Never drive volume/mute/default from Sonicast. Confidence: medium (design); low on pre/post-volume until test; high that a driver is not needed to try this.

## 6. Open questions requiring hardware experiments
- 3.4 pre/post session volume and endpoint volume (steps 1-7).
- Is an unplugged jack, HDMI-without-speakers or disabled-by-default endpoint usable as silent source on the maintainer's machine?
- Does capture continue when B's endpoint is muted at the device level (hardware mute) vs software mute?
- Does moving an app to B via Settings during playback glitch the stream or leave a native stream on A briefly?
- E-CAP-1: INCLUDE scope across endpoints.

## 7. Sources (accessed 2026-12-12)
- S1 PROCESS_LOOPBACK_MODE. https://learn.microsoft.com/en-us/windows/win32/api/audioclientactivationparams/ne-audioclientactivationparams-process_loopback_mode ; Application Loopback sample https://github.com/microsoft/Windows-classic-samples/tree/main/Samples/ApplicationLoopback
- S2 EarTrumpet (per-app routing, MIT [UNVERIFIED]). https://github.com/File-New-Project/EarTrumpet
- S3 SoundSwitch. https://github.com/Belphemur/SoundSwitch
- S4 Windows per-app output setting (user feature; not fetched). https://support.microsoft.com/windows
- S5 Loopback Recording. https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording
- S8 / S9 as in [AUDIO-CAPTURE.md](AUDIO-CAPTURE.md) S11 and https://github.com/alvr-org/ALVR/issues/3427
- S10 Session volume controls. https://learn.microsoft.com/en-us/windows/win32/coreaudio/session-volume-controls (search snippet only)
- S6 Windows driver signing / attestation. https://learn.microsoft.com/en-us/windows-hardware/drivers/dashboard/code-signing-attestation (not fetched)
- S7 Driver signing policy. https://learn.microsoft.com/en-us/windows-hardware/drivers/install/kernel-mode-code-signing-policy--windows-vista-and-later- (not fetched)
- S11 Sample source `LoopbackCapture.cpp` (see S1 repository).
- S12 SysVAD. https://github.com/microsoft/Windows-driver-samples/tree/main/audio/sysvad
- S13 PipeWire. https://docs.pipewire.org/
- S14 PulseAudio modules. https://www.freedesktop.org/wiki/Software/PulseAudio/Documentation/User/Modules/
- S15 ScreenCaptureKit. https://developer.apple.com/documentation/screencapturekit (not fetched)
