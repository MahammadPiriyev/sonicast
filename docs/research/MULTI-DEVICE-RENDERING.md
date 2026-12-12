# MULTI-DEVICE-RENDERING: N concurrent shared-mode render sessions

> Phase 01 research, Workstream B. Design only. Labels: **[C]** confirmed documented, **[P]** proposal, **[H]** engineering hypothesis, **[HW]** hardware-dependent, **[L]** local static observation (read-only registry query on this PC), **[UNKNOWN]** needs experiment.

## 1. Scope

Rendering the canonical stream to N independent endpoints: concurrency model, event-driven vs polling, threads, MMCSS, format negotiation and Windows-side conversion, low-latency periods, volume ownership, buffer/fan-out models, overflow policy, failure isolation. Capture side: [AUDIO-CAPTURE.md](AUDIO-CAPTURE.md). Clock drift and delay alignment algorithms belong to SYNCHRONIZATION (other workstream). Lifecycle and recovery: [DEVICE-LIFECYCLE.md](DEVICE-LIFECYCLE.md). Bluetooth bandwidth limits: BLUETOOTH-SCALABILITY (other workstream).

## 2. Key findings

1. **Nothing in Microsoft's documentation limits the number of concurrent shared-mode `IAudioClient` render streams in one process**, and each client is an independent connection to one endpoint ("An IAudioClient object supports exactly one connection to the audio engine or audio hardware"; each session belongs to exactly one endpoint) [C]. Practical limits (CPU, per-endpoint engine cost, Bluetooth radio, driver quirks) are UNKNOWN; experiment E-MD-1 measures them. This is "supported by design, not guaranteed by an explicit statement" (confidence 90%).
2. **One dedicated event-driven render thread per endpoint, each registered with MMCSS** is the recommended model. A single shared render loop would couple endpoint failures and block on the slowest driver call; `WaitForMultipleObjects` also has a 64-handle ceiling [H, standard Win32 limit; not re-fetched].
3. **Fan-out buffer: one single-writer broadcast ring with an independent read cursor per endpoint** (drop-oldest by advancing the cursor), not ref-counted block queues, for v1 [P]. Capture never blocks, a slow endpoint only hurts itself.
4. **Format: let Windows convert** with `AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY` for rate/format/channel adaptation in v1; keep Sonicast's own code to float32 mixing, channel *mapping* by choice, gain, delay line, and drift handling. Evaluate `AUDCLNT_STREAMFLAGS_RATEADJUST` / `IAudioClockAdjustment` as the drift actuator (section 3.5) [P/UNKNOWN].
5. **Volume: apply per-endpoint gain inside Sonicast's pipeline** (float multiply with ramping). Do **not** write `IAudioEndpointVolume`; use `ISimpleAudioVolume` only as an optional, read-mostly mirror of the Volume Mixer slider [P].
6. **Use "Audio" MMCSS for render threads by default; "Pro Audio" is configurable** [P/H]. Observed registry defaults on this PC: Audio = Medium/priority 6/Background Only; Pro Audio = High/priority 1 [L]. WASAPI itself picks "Pro Audio" only for exclusive-mode streams under 10 ms periods and "Audio" otherwise [C].
7. **IAudioClient3 low-latency shared periods are not a default**: they change the engine period for all apps on that endpoint/mode while active and raise power use; Bluetooth/USB paths gain little [C/H].

## 3. Detailed findings

### 3.1 Concurrent shared-mode sessions in one process

- Sessions: each `IAudioClient::Initialize` assigns the stream to one session (GUID, process-specific by default); "Each session is associated with only one audio endpoint device. If two sessions have identical session GUIDs and process IDs but are associated with different devices, then the system treats the two sessions as separate" [C, S1]. So one process naturally has N sessions on N endpoints; in the Volume Mixer they appear as one app entry per endpoint [C/H].
- Use one session GUID for all Sonicast streams (consistent display name/icon via `IAudioSessionControl`), not N different ones [S1 recommendation: "an application should assign all of its playback streams to the same audio session"].
- Use `AUDCLNT_STREAMFLAGS_NOPERSIST` so Sonicast's slider state is not persisted across runs (render sessions persist volume/mute by default) [C, S2].
- Apartment note: `IAudioClient::Initialize` remarks: "In Windows 8, the first use of IAudioClient to access the audio device should be on the STA thread. Calls from an MTA thread may result in undefined behavior" [C, S2]. Treat as a risk: do `Activate`/`Initialize` on a control thread of known apartment (STA with message-free pump or the same apartment on every attempt) and only the hot path on the render thread. Test both apartments (E-MD-5).
- Exclusive-mode streams by other apps on a target: `AUDCLNT_E_DEVICE_IN_USE` on `Initialize` and `DisconnectReasonExclusiveModeOverride` for a running shared stream [C, S2, S3]; mark that endpoint as `Unavailable(exclusive)` and keep the others running.

### 3.2 Event-driven vs polling

- Shared-mode event-driven: `AUDCLNT_STREAMFLAGS_EVENTCALLBACK`, `hnsBufferDuration = hnsPeriodicity = 0`, `SetEventHandle` before `Start`; "Failure to call SetEventHandle before releasing the stream objects can cause a delay of several seconds"; per wake call `GetCurrentPadding` and write the available frames [C, S2]. Shared-mode needs a single buffer sized by the engine period [C].
- Polling (timer): possible without the flag, sleep about half the buffer then `GetCurrentPadding`. More wakeups/jitter. NAudio's `WasapiPlayer` implements both (waits `3 * latency` on the event, polling sleeps `latency / 2`) [source reading, S6].
- `PKEY_AudioEndpoint_Supports_EventDriven_Mode` is an OEM-populated INF property [C, S4]; a driver that claims event support but never signals is possible on Bluetooth/virtual endpoints [H]. Design: event-driven with a watchdog (no event for 3 engine periods => count as stall; after K stalls switch that endpoint to timer-driven; if the call itself blocks, mark endpoint `Faulted` and isolate).
- Capture side (loopback) is also event-driven from Windows 10 1703 [C, S2/S5 of AUDIO-CAPTURE]; independent of the render choice.

### 3.3 Threading: one thread per endpoint vs single loop

| Model | Pros | Cons | Verdict |
|---|---|---|---|
| Thread per endpoint (event wait) | Failure isolation (a blocked driver call stalls one thread); simple per-endpoint state; per-thread MMCSS; scales to tens of endpoints | N threads; wake storms if all periods align (harmless at 10 ms) | **Recommended** |
| Single loop with `WaitForMultipleObjects` | Fewer threads, deterministic ordering | 64-handle cap; one stalled `GetBuffer`/`ReleaseBuffer` blocks all; hard to isolate faults | Rejected |
| Thread pool / MF RT work queue (`RtwqLockSharedWorkQueue("Audio")`) | Microsoft's own recommendation for WASAPI apps that want Windows to manage audio work items | More complex; callbacks may run on pool threads that also host other items; harder to reason about failure isolation | Evaluate in Phase 02 (E-MD-4) |

Microsoft's low-latency guidance does recommend that WASAPI apps tag work with the Real-Time Work Queue API (class "Audio"/"ProAudio") instead of private threads so Windows can manage interference [C, S7]; this is a refinement, not a requirement.

### 3.4 MMCSS

- API: `AvSetMmThreadCharacteristics(taskName, &taskIndex)` on each audio thread; `AvRevertMmThreadCharacteristics` on exit [C, S8]. Failure returns a null handle: treat as non-fatal and log once.
- Task semantics: scheduling category High (priority 23-26, "designed for Pro Audio tasks"), Medium (16-22, foreground app), Low (8-15). `SystemResponsiveness` default 20 reserves CPU for low-priority work (value observed on this PC: 20) [C/L, S8].
- Local defaults [L]: Audio: Medium, Priority 6, BackgroundOnly True. Pro Audio: High, Priority 1, BackgroundOnly False. Playback: Medium, 3. Capture: Medium, 5.
- Recommendation [P/H]: `"Audio"` for render threads (shared-mode periods are 10 ms class), `"Pro Audio"` optional per advanced setting and for the capture thread only if measured glitches demand it. Rationale: N threads at High category compete with real pro-audio applications and with each other; Microsoft's own WASAPI uses "Pro Audio" only for exclusive PCM < 10 ms [C, S3]. Validate with glitch counters under CPU load (E-MD-3).
- NAudio's `WasapiPlayer` takes an optional MMCSS task name and calls `AvSetMmThreadCharacteristics` on its playback thread [source reading, S6].

### 3.5 Shared-mode format and conversion

- `GetMixFormat` returns the engine's shared-mode format (the "Default Format" in the Sound control panel); callable before `Initialize`; caller frees with `CoTaskMemFree` [C, S2].
- Without conversion flags a shared-mode stream must use the mix format (or a format `IsFormatSupported` accepts). With `AUTOCONVERTPCM`, "a channel matrixer and a sample rate converter are inserted as necessary to convert between the uncompressed format supplied to Initialize and the audio engine mix format"; `SRC_DEFAULT_QUALITY` with it selects "a sample rate converter with better quality than the default conversion but with a higher performance cost" and "should be used if the audio is ultimately intended to be heard by humans" [C, S9].
- Evaluation vs own resampler:

| Aspect | Windows AUTOCONVERTPCM (+SRC_DEFAULT_QUALITY) | Sonicast resampler (NAudio WDL/MF resampler/custom) |
|---|---|---|
| CPU on our threads | none (done in the audio engine, `audiodg`) | on our render thread or a helper |
| Determinism/quality control | quality tier fixed by Windows; unspecified algorithm | full control |
| Variable ratio (drift correction) | not exposed; see RATEADJUST | native |
| Real-time safety | n/a | must be allocation-free |
| Complexity | lowest | highest |

  Conclusion [P]: v1 uses Windows conversion for fixed-ratio rate/format/channel adaptation. A Sonicast resampler is only needed if (a) RATEADJUST proves insufficient for drift, or (b) per-endpoint channel mapping must be non-trivial. NAudio 3.x `WasapiPlayer.Init` already uses `AutoConvertPcm | SrcDefaultQuality` in standard shared mode [source reading, S6].
- **Drift actuator candidate: `AUDCLNT_STREAMFLAGS_RATEADJUST` + `IAudioClockAdjustment::SetSampleRate`** (Windows 7+, render, shared mode only) [C, S9]. A Microsoft engineer describes its intended scenario as pulling from a real-time source into a real-time sink whose clocks are nominally equal but drift (e.g. 44100 vs 44100.4) [S10, informal]. That is exactly the Sonicast case. UNKNOWN: whether it can be combined with AUTOCONVERTPCM, granularity and range, behaviour on Bluetooth and USB endpoints, audibility. Experiment E-MD-2. Hand to the synchronization workstream.
- Channel mapping: `AUTOCONVERTPCM` matrixes between channel layouts; Sonicast needs its own mapping step for user-chosen routing (e.g. "mono-sum to this speaker", "L only") before the Windows conversion [P].

### 3.6 IAudioClient3 low-latency shared mode

- Windows 10 (1607+): `IAudioClient3::GetSharedModeEnginePeriod`, `GetCurrentSharedModeEnginePeriod`, `InitializeSharedAudioStream`; driver-declared minimum buffer sizes; "if one application requests the usage of small buffers, then the audio engine will start transferring audio using that particular buffer size. In that case, all applications that use the same endpoint and mode will automatically switch to that small buffer size" [C, S7]. `AUDCLNT_E_ENGINE_PERIODICITY_LOCKED` if the engine already runs a different period [C, S7].
- Cost: more CPU wakeups and power ("Low latency means higher power consumption"), [C, S7]. Benefit for Sonicast: reduces a *known* component only on wired HDAudio/USB endpoints; Bluetooth latency is dominated by the codec/link [HW].
- Recommendation [P]: default period (engine default, ~10 ms [C, S7: "default buffer size (10 ms)"]); optional per-endpoint "low latency" toggle for wired endpoints in a later phase; NAudio exposes it (`WasapiPlayerBuilder.WithLowLatency`, with `LowLatencyActive` and a reported reason when not honoured [source reading, S6]).
- Estimated latency per endpoint should come from `GetStreamLatency`/`GetDevicePeriod` plus buffer fill; label as **estimated**; measured latency requires loopback-based measurement (SYNCHRONIZATION).

### 3.7 Volume: session vs endpoint

| Control | Scope | Facts | Sonicast stance |
|---|---|---|---|
| In-pipeline gain | our stream only | no OS state | **Primary** (ramped float multiply per endpoint; also supports "master" gain) |
| `ISimpleAudioVolume` | Sonicast session on that endpoint | Appears in Volume Mixer; persists across restarts unless NOPERSIST; effective volume = client x system policy, applied before mixing; no effect on exclusive-mode streams [C, S2, S11] | Optional mirror: read/subscribe (`IAudioSessionEvents::OnSimpleVolumeChanged`) so the Mixer and Sonicast agree; do not rely on it for balance |
| `IAudioEndpointVolume` | the whole endpoint (all apps, hardware/Bluetooth absolute volume) | Changes the user's system volume; also the only control for exclusive streams [C, S3] | **Do not write.** Read for UI display, caps and "volume mismatch" hints |

Reasons: never change global Windows state (R6 in FEEDBACK-PREVENTION), avoid persistence surprises, keep per-endpoint trim independent of the user's system volume, and avoid fighting Bluetooth absolute volume [P/H].

### 3.8 Buffer models for fan-out

Candidates:

| Model | Allocation | Slow endpoint | Complexity | Notes |
|---|---|---|---|---|
| Shared immutable blocks, ref-counted, pooled | pool, no GC if pooled | holds refs, pool exhaustion if not bounded | medium-high (refcount atomics, return paths, dynamic readers) | Good when blocks carry rich metadata |
| Per-endpoint SPSC ring (copy per endpoint) | N copies of every block | isolated; each ring drops its own | low-medium | Extra memory bandwidth (small: 48 kHz stereo float = 384 kB/s) |
| **Single-writer broadcast ring + per-reader cursor** | one ring, zero copies on write | reader detects lag, jumps forward (drop-oldest) | low-medium | Dynamic add/remove readers via a copy-on-write reader array (no fixed slot count); recommended |
| Blocking queue per endpoint | - | back-pressure to capture | - | **Rejected**: violates "slow endpoint never blocks others" |

Design sketch [P]:
- Ring of float32 frames with capacity for the max configured delay + headroom (several seconds) plus a parallel timestamp/sequence slot per block; one writer (capture thread) publishes `writeSeq` with a release store.
- Each endpoint owns `readSeq` (its own cache line). Readers copy from the ring into their stage buffers. No locks; no allocation on audio threads after start. The writer never needs to know its readers (each reader detects its own lag), so the control thread manages readers as an immutable array swapped copy-on-write on add/remove — no fixed endpoint maximum (D-013). _[Edit after review: replaced the earlier fixed `ReaderSlot[MaxEndpoints]` sketch.]_
- **Overflow policy: drop-oldest per endpoint**: if `writeSeq - readSeq > capacity - guard`, set `readSeq = writeSeq - targetFill`, increment `droppedFrames`, raise an event flag (consumed off the audio thread). Capture is never blocked. **Underrun policy**: render silence (`AUDCLNT_BUFFERFLAGS_SILENT`) and count `underruns`; the endpoint's pipeline re-primes to `targetFill` before resuming.
- Backpressure never propagates upstream; health counters feed the UI and the recovery state machine.
- Pooled ref-counted blocks remain an option if later stages (e.g. offline DSP) need ownership transfer; not needed for v1.
- .NET specifics [P/H]: preallocated `float[]`/`NativeMemory` pinned buffers; no LINQ/closures/boxing on audio threads; hot COM calls through `PreserveSig` signatures so failure HRESULTs are return codes, not exceptions; consider `GCSettings.LatencyMode = SustainedLowLatency` during playback. NAudio's wrappers throw `COMException`/`CoreAudioException` on failure HRESULTs (acceptable only on failure edges, not in steady state).

### 3.9 Failure isolation

- Each endpoint pipeline = {thread, `IAudioClient`, `IAudioRenderClient`, read cursor, stage buffers, state machine} with no shared mutable state except the broadcast ring and atomics [P].
- Every COM call on the render thread is guarded; an `AUDCLNT_E_DEVICE_INVALIDATED`, `AUDCLNT_E_RESOURCES_INVALIDATED`, `AUDCLNT_E_SERVICE_NOT_RUNNING` or exception moves only that endpoint to `Faulted` and posts an event to the supervisor (see DEVICE-LIFECYCLE). The thread exits or parks; `Stop()` on a hung client is performed with a timeout and the client is abandoned (leaked) rather than blocking others, with a log entry [P/H].
- Start/stop ordering per endpoint uses a dedicated control thread so the UI never calls `Initialize`/`Start` directly.
- Goal "5 active endpoints, 1 fails, 4 continue": acceptance test in the PoC with a forced failure per endpoint (fault injection interface) plus a physical unplug test (PENDING HARDWARE VERIFICATION).

## 4. Risks and mitigations

| Risk | Mitigation |
|---|---|
| Unknown concurrency ceiling (CPU/driver/BT) | E-MD-1 with N = 2, 4, 8, 12; surface soft limit in UI based on measurement |
| Event never signals on some drivers | Watchdog and timer fallback |
| MMCSS "Pro Audio" N threads starve system | Default "Audio"; make configurable; measure |
| GC pauses glitch audio | Allocation-free hot paths; pre-JIT/ReadyToRun; avoid finalizers on audio objects |
| RATEADJUST not available with AUTOCONVERT or too coarse | Fall back to own variable-ratio resampler |
| Another app switches endpoint to exclusive mode | Treat as `Unavailable`, auto-retry with backoff |
| Windows engine period changes (another app uses IAudioClient3) | Re-read `GetCurrentSharedModeEnginePeriod`, adjust watchdog thresholds |

## 5. Recommendation and confidence

Thread-per-endpoint, event-driven shared mode with watchdog, MMCSS "Audio" (configurable), `AUTOCONVERTPCM | SRC_DEFAULT_QUALITY`, in-pipeline gain, broadcast ring with per-endpoint drop-oldest. **Confidence 80%** for the architecture; 50% for RATEADJUST as drift actuator (unverified); 85% that N >= 5 endpoints work technically on this PC, subject to Bluetooth limits.

## 6. Open questions / experiments

| ID | Question | Method |
|---|---|---|
| E-MD-1 | How many concurrent shared render streams (HDA + USB + BT + HDMI) run glitch-free; CPU per stream | PoC with N sine renderers; log underruns, `GetCurrentPadding` jitter, CPU. PENDING HARDWARE VERIFICATION for BT/USB |
| E-MD-2 | `RATEADJUST` + `AUTOCONVERTPCM` compatibility, range, granularity, audibility per transport | Set rate +/-0.1%, observe via loopback of the endpoint |
| E-MD-3 | MMCSS Audio vs Pro Audio glitch counts under 100% CPU stress | A/B test, 10 min |
| E-MD-4 | RT work queue vs dedicated threads | A/B test |
| E-MD-5 | Activation/Initialize apartment sensitivity (STA vs MTA) | Matrix test on all endpoint types |
| E-MD-6 | Event-signalling reliability on BT A2DP and Intel SST offload endpoints | Count missed events over 30 min |
| E-MD-7 | Behaviour when engine period is changed by another app via IAudioClient3 | Run a low-latency tool concurrently |

## 7. Sources

- S1 Microsoft Learn, "Audio Sessions" (2025-03-11). https://learn.microsoft.com/en-us/windows/win32/coreaudio/audio-sessions
- S2 Microsoft Learn, "IAudioClient::Initialize" (2025-09-05). https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-initialize
- S3 Microsoft Learn, "Exclusive-Mode Streams" (2026-07-17). https://learn.microsoft.com/en-us/windows/win32/coreaudio/exclusive-mode-streams
- S4 Microsoft Learn, "Audio Endpoint Properties" (2026-08-27). https://learn.microsoft.com/en-us/windows/win32/coreaudio/audio-endpoint-properties
- S5 see AUDIO-CAPTURE.md sources.
- S6 NAudio `src/NAudio.Wasapi/WasapiPlayer.cs` and package NAudio.Wasapi 3.3.0 (read from GitHub main, 2026-12-12). https://github.com/naudio/NAudio/blob/main/src/NAudio.Wasapi/WasapiPlayer.cs
- S7 Microsoft Learn, "Low Latency Audio" (2025-03-26). https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/low-latency-audio
- S8 Microsoft Learn, "Multimedia Class Scheduler Service" (2025-07-16). https://learn.microsoft.com/en-us/windows/win32/procthread/multimedia-class-scheduler-service
- S9 Microsoft Learn, "AUDCLNT_STREAMFLAGS_XXX Constants" (2025-09-03). https://learn.microsoft.com/en-us/windows/win32/coreaudio/audclnt-streamflags-xxx-constants
- S10 Matthew van Eerde blog comment thread (informal, Microsoft engineer replies). https://learn.microsoft.com/en-us/archive/blogs/matthew_van_eerde/sample-wasapi-loopback-capture-record-what-you-hear
- S11 Microsoft Learn, "Session Volume Controls" (2025-03-11). https://learn.microsoft.com/en-us/windows/win32/coreaudio/session-volume-controls
- Local observation [L]: `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile` read-only query on Windows 11 build 26300 (2026-12-12).
