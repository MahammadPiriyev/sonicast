# FEEDBACK-PREVENTION: recursion, doubling and the rule set Sonicast must enforce

> Phase 01 research, Workstream B. Design only. Evidence labels as in [AUDIO-CAPTURE.md](AUDIO-CAPTURE.md): **[C]** documented, **[P]** proposal, **[H]** engineering hypothesis (derived reasoning, not measured), **[UNKNOWN]** needs experiment. All behavioural claims about loops are analysis; none were measured.

## 1. Scope

What happens when Sonicast captures endpoint A and renders to A, B, C; how process-loopback EXCLUDE changes that; what happens to the original playback on A; default-device changes; the enforceable rules. Capture mechanics: [AUDIO-CAPTURE.md](AUDIO-CAPTURE.md). Delay alignment of a native copy: SYNCHRONIZATION (other workstream).

## 2. Key findings

1. **Two distinct problems must not be conflated.**
   - **Recursion (feedback loop):** Sonicast's own output re-enters its capture. Happens with endpoint loopback when a target equals the captured endpoint. Dangerous (unbounded/looping, may reach full scale).
   - **Doubling (native duplicate):** the original app keeps playing natively to its endpoint A while Sonicast plays a delayed copy to A as well. Happens with *any* capture method, including process-loopback EXCLUDE, whenever A is also a Sonicast target. Not a loop, but an echo/comb-filter and level boost.
2. Process-loopback EXCLUDE(self) **eliminates recursion by construction** (Sonicast's streams, on any endpoint, are not in the capture) [C: documented exclusion of the target tree; S1] but **does not remove doubling** [H].
3. Endpoint loopback on A with a render stream to A is a true recursive loop [C: loopback is "the global mix that the audio device plays", S2; consequence H]. It also contaminates B and C with echoes, because B and C receive the (delayed) A-mix that includes the A-copy.
4. The original source **always continues to play natively** on whichever endpoint(s) the app targets; loopback capture is a copy, never a redirect [C: "WASAPI copies the output stream from the audio engine into the loopback application's capture buffer, in addition to copying the audio data to the hardware's render pin", S2].
5. A native stream cannot be delayed by Sonicast, so any endpoint with native playback has a **latency floor** the other endpoints cannot go below (they can only be delayed, never advanced) [H, derived]. This is a design constraint for the synchronization workstream, not something audio plumbing can fix.

## 3. Detailed analysis

### 3.1 Scenario matrix (capture A, render A + B + C)

Let L_cap = capture latency (about one engine period, ~10 ms typical in shared mode, hardware dependent [HW]), L_r(x) = Sonicast render latency to x, g = Sonicast end-to-end gain (volume, mixing; 1.0 = unity).

| Capture method | Targets | What the listener hears | Loop? |
|---|---|---|---|
| Endpoint loopback of A | A, B, C | A: native + Sonicast copy (delay L_cap + L_r(A)) + that copy re-captured and replayed (delay k*(L_cap+L_r(A))). B, C: the source plus echoes of the A recursion. | **Yes**. With g = 1 an impulse repeats forever; continuous content builds as a comb filter, may accumulate until clipping. With g < 1 it decays geometrically (g^k). [H] |
| Endpoint loopback of A | B, C only | A: native only. B, C: delayed copy. | No |
| Process loopback EXCLUDE(self) | A, B, C | A: native + one delayed copy (doubling). B, C: one delayed copy each. | **No** |
| Process loopback EXCLUDE(self) | B, C only | A: native. B, C: delayed copy. | No (native on A is "native output") |
| Virtual cable source V, default = V | A, B, C (all physical) | Each of A, B, C: exactly one delayed copy; no native playback. | No (V is not a target) |

Notes:
- Loopback on A only contains streams *to A*; the B and C streams are not in the A mix. Recursion exists only for the target equal to the captured endpoint (plus its echo propagating via the capture).
- Under process loopback EXCLUDE with the assumed all-endpoint scope (AUDIO-CAPTURE E-CAP-1), the capture contains **every other process's** audio regardless of endpoint. So if app X plays to A and app Y plays to B, Sonicast's capture holds X+Y; rendering that to B duplicates Y on B (native Y plus Sonicast Y). **Doubling can therefore affect any endpoint that receives any native stream, not only the "default".** [H, follows from the scope conclusion]
- Even Sonicast's own UI sounds or helper processes are covered by the tree rule; but **a second Sonicast instance or another capture/routing tool** (which renders its own copy) is not excluded: its output will be captured and may loop. Rule R7 below.

### 3.2 How EXCLUDE(self) prevents recursion

- Activation passes Sonicast's PID with `PROCESS_LOOPBACK_MODE_EXCLUDE_TARGET_PROCESS_TREE`; "Render streams from the specified process and its child processes are excluded from the activated process loopback stream" [C, S1].
- Therefore every `IAudioClient` render stream Sonicast opens (to A, B, C or anything) is outside the capture. Recursion cannot occur through audio engine mixing, independent of routing choices [C/H].
- Residual leaks [UNKNOWN, experiments in section 7]: (a) audio that Sonicast causes to be rendered by *another* process (e.g. Media Foundation/`audiodg` are not render clients in this sense; but out-of-process COM servers or a WebView2 renderer for the UI are separate processes and are children only if spawned by Sonicast); (b) PID reuse/late child processes (E-CAP-4); (c) endpoints with hardware loopback (analogue cable between outputs) are outside any software control.

### 3.3 What happens on endpoint A in EXCLUDE mode (native vs copy)

- A keeps rendering whatever apps send to it. Windows has no per-process "mute from endpoint A but keep capturable" in user mode that Sonicast may use [H]; muting an endpoint's volume/mute does not affect loopback or (per one report) process loopback because capture is pre-volume [H, S3] but it **does** silence what the user hears natively; since Sonicast must not change Windows audio settings on its own, this is user-driven.
- Options for endpoint A:
  1. **Exclude A from targets** (recommended default when A receives native playback). Then A is the "native output" in the UI and the other endpoints are delay-aligned *toward it* (they can only be delayed: B and C will lag A by at least L_cap + L_r(B) - L_native(A), and never lead). [P]
  2. **Include A as a "copy" target** and warn "A will play twice (native and delayed copy)". Allowed only as an expert override. [P]
  3. **Silent source**: user sets Windows default to a virtual/dummy endpoint (AUDIO-CAPTURE section 3.4/3.5) so there is no audible native playback; all physical endpoints are normal targets. [P]
- Because B or C may be Bluetooth with latency in the hundreds of ms [HW, see BLUETOOTH-SCALABILITY], a native A will be heard that much earlier. That is expected behaviour of the architecture, not a bug; expose it as "native path (not alignable)". For A/V sync Sonicast cannot help video playback (no video delay hook); out of scope.

### 3.4 Default-device changes

- Windows can switch the default render device while Sonicast runs (user action, device unplug, headset connect). Any of the following can then become a feedback path:
  - Under endpoint loopback: the **new default** is not the endpoint captured; Sonicast's chosen "source" endpoint may now be a target, or a target may now be the thing apps play to (new native). Rules R1/R5 must be re-validated on every default change.
  - Under process loopback: apps now play natively on a different endpoint D; if D is a Sonicast target, doubling appears on D (no loop).
- On `OnDefaultDeviceChanged` Sonicast must re-run routing validation off the notification thread, mark violations, and mute/stop the offending pipeline *before* the next render period if a recursion path exists (endpoint-loopback mode only) [P]. See DEVICE-LIFECYCLE for callback rules ("methods must be nonblocking", S4).
- "Communications" default (`eCommunications`) can differ from the console/multimedia default; telephony apps use it. The validator must consider all three roles [C: Windows tracks defaults per role, S5].

### 3.5 Other loop topologies

- Hardware: analogue loopback cable or "listen to this device" on a capture device that is fed by one of the targets creates a loop outside the audio engine's knowledge. Sonicast cannot detect it; mitigate with the optional safety limiter and a kill switch. [H]
- "Listen to this device" (Windows feature that renders a capture endpoint to a render endpoint): if the capture endpoint is Stereo Mix or a virtual cable that mirrors a target, loops arise. Detect by name heuristics only. [H]
- Virtual-cable source: if a cable's *capture* side is routed by another tool to a Sonicast target while Sonicast captures the cable's render side, loops arise; only the user can create this. [H]

## 4. Rule set Sonicast must enforce

| # | Rule | Applies to | Enforcement |
|---|---|---|---|
| R1 | **In endpoint-loopback mode, the captured endpoint must never be a render target.** Compare by exact canonical endpoint ID (sibling endpoints of the same container are handled by R4 as a warning) | B, C modes | Hard block at routing validation and at pipeline start; cannot be overridden |
| R2 | In process-loopback EXCLUDE mode, the target PID must be Sonicast's own PID; never `INCLUDE` with a PID that is Sonicast or its children | A mode | Assertion at activation |
| R3 | Endpoints that receive native playback are tagged `Native`. **PoC definition (D-010):** the default render endpoint for the Console/Multimedia role only (the Communications default and active-session detection are deferred; session detection must ignore Sonicast's own sessions). Native endpoints and are **excluded from targets by default** in EXCLUDE mode; opt-in "double playback" override with a visible warning | A mode | UI + validator |
| R4 | A virtual/loopback-sibling endpoint (same container as the captured endpoint, or a known cable device) produces a **warning** when selected as a target for its own source | all | Validator, heuristic (warning only) |
| R5 | Re-validate rules on every device add/remove/state change, default-device change (all roles) and capture rebuild; apply on a non-callback thread | all | State machine in DEVICE-LIFECYCLE |
| R6 | Sonicast never changes Windows default devices, endpoint volume, mute, or enhancements | all | Design principle |
| R7 | Detect other Sonicast instances (named mutex) and refuse to run a second capture that includes the first's output; warn about third-party routers | all | Single instance |
| R8 | Capture-side start gate: do not start render pipelines until capture mode and exclusions are confirmed; on any validator failure, mute the offending pipeline within one render period | all | Pipeline controller |
| R9 | Optional safety: per-endpoint soft limiter and overall -1 dBFS ceiling to bound damage from unforeseen loops; kill switch hotkey/button | all | Config |
| R10 | Log (outside audio threads) every routing decision with endpoint IDs and mode, for diagnosing user reports | all | Logging |

## 5. Risks and mitigations

| Risk | Mitigation |
|---|---|
| EXCLUDE scope assumption wrong (default-only) | Then non-default native streams are not duplicated, only default-endpoint ones; R3 remains conservative. Run E-CAP-1 |
| User wants all N devices incl. the native one | Offer silent-source setup guide; explain latency floor honestly |
| Latency floor surprises users | UI label "native path, not delay-alignable"; measured vs estimated labels (project rule) |
| Heuristic sibling detection false positives | R1 uses exact ID; heuristics only add warnings |

## 6. Recommendation

- Adopt EXCLUDE(self) as the default capture so recursion is impossible by construction; layer R1-R10 validation regardless, because fallback B and virtual-cable setups reintroduce recursion risk. Treat "native endpoint" as a first-class concept in the routing model. **Confidence: 85%** that the rule set is sufficient; 70% that EXCLUDE behaves as documented in all cases until E-FB experiments run.

## 7. Open questions / experiments

| ID | Question | Method |
|---|---|---|
| E-FB-1 | Confirm EXCLUDE(self) captures none of Sonicast's own render streams to A, B and the default (same as E-CAP-7) | PoC tone to each endpoint, capture RMS |
| E-FB-2 | Quantify endpoint-loopback recursion decay with g = 1 and 0.5 on a throwaway endpoint, with a protective limiter and low volume (supervised; PENDING HARDWARE VERIFICATION) | Render capture to its own endpoint; measure RMS vs time |
| E-FB-3 | Does a child process spawned by Sonicast (e.g. UI helper) leak into the capture? | Spawn child playing tone |
| E-FB-4 | Default-device change during run: does the loopback client survive and which endpoint does it keep? | Switch default while capturing |
| E-FB-5 | Doubling audibility threshold for native + delayed copy at L=20/50/150 ms (listening) | Listening test, PENDING HARDWARE VERIFICATION |

## 8. Sources

- S1 Microsoft Learn, "PROCESS_LOOPBACK_MODE". https://learn.microsoft.com/en-us/windows/win32/api/audioclientactivationparams/ne-audioclientactivationparams-process_loopback_mode (2024-02-22); and Application Loopback sample README https://github.com/microsoft/Windows-classic-samples/tree/main/Samples/ApplicationLoopback
- S2 Microsoft Learn, "Loopback Recording" (2025-04-16). https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording
- S3 alvr-org/ALVR issue #3427 (pre-volume capture report; secondary). https://github.com/alvr-org/ALVR/issues/3427
- S4 Microsoft Learn, "IMMNotificationClient" (callbacks must be nonblocking). https://learn.microsoft.com/en-us/windows/win32/api/mmdeviceapi/nn-mmdeviceapi-immnotificationclient
- S5 Microsoft Learn, "Device Events" (default per role). https://learn.microsoft.com/en-us/windows/win32/coreaudio/device-events
- Cross-references: [AUDIO-CAPTURE.md](AUDIO-CAPTURE.md), [DEVICE-LIFECYCLE.md](DEVICE-LIFECYCLE.md), [ENDPOINT-ABSTRACTION.md](ENDPOINT-ABSTRACTION.md), [MULTI-DEVICE-RENDERING.md](MULTI-DEVICE-RENDERING.md).
