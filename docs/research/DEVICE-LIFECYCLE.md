# DEVICE-LIFECYCLE: notifications, invalidation, recovery state machine

> Phase 01 research, Workstream B. Design only. Labels: **[C]** documented, **[P]** proposal, **[H]** engineering hypothesis, **[HW]** hardware-dependent, **[L]** local static observation, **[UNKNOWN]** needs an experiment. No fault, unplug, sleep or service-restart experiment was run (they affect the user's system; marked PENDING HARDWARE VERIFICATION where hardware or service control is needed).

## 1. Scope

Everything that can change under a running Sonicast: endpoint add/remove/state/default/property events, `IAudioClient` failures, session disconnects, format changes, sleep/resume, Audio service restart, Bluetooth reconnect, USB unplug, and how each endpoint pipeline recovers or fails alone. Endpoint identity: [ENDPOINT-ABSTRACTION.md](ENDPOINT-ABSTRACTION.md). Render threads: [MULTI-DEVICE-RENDERING.md](MULTI-DEVICE-RENDERING.md). Capture-side events: [AUDIO-CAPTURE.md](AUDIO-CAPTURE.md).

## 2. Key findings

1. **`IMMNotificationClient` callbacks must be nonblocking**: never wait on a synchronization object, never call `RegisterEndpointNotificationCallback`/`UnregisterEndpointNotificationCallback` inside them, never release the last reference to an MMDevice API object inside them [C, S1]. Design: callback only copies the endpoint ID string and enqueues a record; all COM work happens on the supervisor thread [P].
2. **`AUDCLNT_E_DEVICE_INVALIDATED` is the universal "this stream is dead" signal** (unplugged, reconfigured, disabled, removed). Documented recovery for a specific-device app: release every WASAPI interface on the device, try to activate a new `IAudioClient` on the same device, and if that fails wait for the device or ask the user [C, S2]. Sonicast targets are specific devices, so this is the recovery pattern.
3. **`IAudioSessionEvents::OnSessionDisconnected` gives the reason** (device removal, audio service shutdown, format changed, WTS logoff/disconnect, exclusive-mode override) and arrives asynchronously even when the stream is not running [C, S2, S3].
4. **Disabling a device in Mmsys.cpl does not invalidate a running stream** (it keeps playing); disabling in Device Manager effectively removes the device [C, S4]. `DEVICE_STATE_DISABLED` must therefore not by itself tear a pipeline down [P].
5. **If the Windows audio service dies unexpectedly clients get no notification**; the first failing call (e.g. `GetCurrentPadding`) returns `AUDCLNT_E_SERVICE_NOT_RUNNING` [C, S3]. Whether the `IMMDeviceEnumerator` and its callback registration survive an Audiosrv restart: UNKNOWN (E-LC-3); design assumption: recreate the enumerator and re-register [P/H].
6. **Goal "5 active, one fails, four continue"** is achieved by construction: independent pipelines, supervisor owns recovery, callbacks never touch pipelines directly (section 4).

## 3. Detailed findings

### 3.1 Notification callbacks

| Callback | Documented meaning | Sonicast action (enqueued, handled on supervisor) |
|---|---|---|
| `OnDeviceAdded(id)` | new endpoint added | Refresh `EndpointInfo`; if a saved target matches (re-match rules) and `Active`, schedule start |
| `OnDeviceRemoved(id)` | endpoint removed from system | Mark `Absent`; pipeline (if any) -> `Faulted(DeviceRemoved)` |
| `OnDeviceStateChanged(id, state)` | `ACTIVE`, `DISABLED`, `NOTPRESENT`, `UNPLUGGED` | `ACTIVE`: eligible; `NOTPRESENT`/`UNPLUGGED`: tear down pipeline gracefully; `DISABLED`: mark non-selectable, do **not** kill a running stream (S4) |
| `OnDefaultDeviceChanged(flow, role, id)` | default for a role changed | Re-run routing validation (FEEDBACK-PREVENTION R5); capture-follow-default rebuild in fallback B; ignore capture flow |
| `OnPropertyValueChanged(id, key)` | a property changed | Filter by key (format, name); **high frequency** (a volume change fires it in NAudio's wrapper docs); ignore keys not needed |

Threading and rules:
- Callbacks run on a Windows audio worker thread; they must be nonblocking and must not release the final reference to MMDevice objects [C, S1]. Microsoft's own sample calls `GetDevice`/`OpenPropertyStore` inside callbacks to print names [C, S5], but the formal rules above take precedence; Sonicast does no COM calls there.
- Never dispose pipelines, players or the enumerator from inside a callback (deadlock risk) [C/H; NAudio's `MMDeviceNotificationClient` doc says the same for its synchronous mode: "handlers must be nonblocking and must not call back into the audio stack (e.g. disposing a player/recorder), which risks a deadlock" (S6)].
- **Debounce and coalesce** per endpoint ID (suggested 250-500 ms window): one physical action produces bursts (state + property + default events; Bluetooth connect shows several property changes) [H; E-LC-1 measures the real sequences].
- `OnDefaultDeviceChanged` fires per role (and flow); coalesce.
- NAudio 3.x `MMDeviceNotificationClient` offers events marshalled to a captured `SynchronizationContext` (UI thread) by default or raw on the audio thread with `useSynchronizationContext: false` [S6]; Sonicast should use the raw mode and its own queue (UI thread marshalling would make the supervisor depend on the UI).

### 3.2 Error codes seen on the stream path

| HRESULT | Where | Meaning (documented) | Sonicast classification |
|---|---|---|---|
| `AUDCLNT_E_DEVICE_INVALIDATED` | many calls after disconnect, `Initialize` | unplugged, reconfigured, disabled, removed [C, S7, S2] | Recoverable-by-reopen; wait for ACTIVE |
| `AUDCLNT_E_RESOURCES_INVALIDATED` | `Initialize` etc. | stream suspended; exclusive/offload stream disconnected; packaged app quiesced; "protected output" stream closed [C, S7] | Recoverable; retry with backoff |
| `AUDCLNT_E_SERVICE_NOT_RUNNING` | any | audio service not running [C, S7, S3] | Global; supervisor-level recovery |
| `AUDCLNT_E_DEVICE_IN_USE` | `Initialize` | exclusive owner exists (or shared device and caller asked exclusive) [C, S7] | `Unavailable(exclusive)`; retry at low rate |
| `AUDCLNT_E_UNSUPPORTED_FORMAT` | `Initialize` | engine does not support the format [C, S7] | Re-probe via `GetMixFormat`; permanent after N tries |
| `AUDCLNT_E_ENDPOINT_CREATE_FAILED` | `Initialize` | endpoint creation failed (unplug/reconfig) [C, S7] | Recoverable |
| `AUDCLNT_E_CPUUSAGE_EXCEEDED` | `Initialize` | engine CPU budget exceeded (default max 40% of period; throttle value 10-90%) [C, S7] | Raise watchdog; consider fewer/lighter streams (relevant to many-endpoint scale) |
| `AUDCLNT_E_ENGINE_PERIODICITY_LOCKED` / `_FORMAT_LOCKED` | IAudioClient3 init | engine already runs another period/format [C, S8] | Fall back to default period |
| `E_ALREADY_INITIALIZED` after a failed `Initialize` | `Initialize` | must release and re-create the `IAudioClient` [C, S7] | Always create a fresh client per attempt |

### 3.3 Session disconnect reasons

| `AudioSessionDisconnectReason` | Documented meaning [C, S3] | Pipeline reaction |
|---|---|---|
| `DisconnectReasonDeviceRemoval` | user removed the endpoint | `Faulted(Removed)`; watch for re-add |
| `DisconnectReasonServerShutdown` | Windows audio service stopped | All pipelines + capture `Recovering(ServiceDown)`; poll Audiosrv availability |
| `DisconnectReasonFormatChanged` | stream format changed for the device | Rebuild that endpoint with fresh `GetMixFormat`; rate/channel change may require pipeline stage reconfiguration |
| `DisconnectReasonSessionLogoff` | user logged off the WTS session | Suspend until session active [H] |
| `DisconnectReasonSessionDisconnected` | WTS session disconnected (RDP, fast user switching, lock?) | Suspend; resume on reconnect [H] |
| `DisconnectReasonExclusiveModeOverride` | shared session closed so another app can open exclusive | `Unavailable(exclusive)`; retry with backoff; never contest |

After a disconnect the session manager closes the streams and "invalidates all outstanding requests"; the client should release all interface references for the closed stream and its service interfaces [C, S3]. Register `IAudioSessionEvents` on each render client's session control (through `IAudioClient::GetService(IAudioSessionControl)`) to get disconnects even when the stream is not running [C, S2]. NAudio exposes the enum and a callback class (`AudioSessionEventsCallback.OnSessionDisconnected`) [source, S6].

### 3.4 Event-by-event handling

| Event | Detection | Expected effect | Recovery notes |
|---|---|---|---|
| USB unplug | `OnDeviceStateChanged`(NOTPRESENT) or `OnDeviceRemoved`; `DEVICE_INVALIDATED` on next `GetCurrentPadding`/`GetBuffer`; session disconnect(DeviceRemoval) | Pipeline dies | USB endpoint ID unchanged on replug [C, S9]; auto-resume if user-selected |
| Bluetooth disconnect | state change to UNPLUGGED/NOTPRESENT [L: stale BT entries are 4/8]; invalidated | Pipeline dies | Re-open after ACTIVE; expect seconds of delay and possible profile switch [HW]; backoff, do not hammer |
| Bluetooth profile switch (A2DP <-> HFP) | sibling endpoint becomes ACTIVE, other NOTPRESENT [L] | Active endpoint ID changes | Do not auto-follow to HFP (ENDPOINT-ABSTRACTION 3.3); notify |
| Format change by user | `DisconnectReasonFormatChanged` / `DEVICE_INVALIDATED` | Stream closed | Rebuild |
| Exclusive-mode app starts | `DisconnectReasonExclusiveModeOverride`; `DEVICE_IN_USE` on reopen | Endpoint unavailable | Poll at 2-5 s |
| Device disabled in Sound settings | state DISABLED; running stream continues [C, S4] | none until reconfigure | Mark non-selectable |
| Device disabled in Device Manager | acts like removal [C, S4] | Pipeline dies | As removal |
| Default device changed | `OnDefaultDeviceChanged` | Routing validation; capture rebuild (fallback B) | FEEDBACK-PREVENTION |
| Audio service restart/crash | `SERVICE_NOT_RUNNING`, session disconnect (ServerShutdown) when graceful | Everything dies | Recreate enumerator and callback registration, rebuild capture then renders [P/H]; E-LC-3 |
| Sleep/resume | UNKNOWN; `AUDCLNT_E_RESOURCES_INVALIDATED` lists "The stream is suspended" [C, S7] | Streams invalid after resume | On suspend: stop pipelines cleanly; on resume: delay 1-3 s (BT/USB re-enumeration), then rebuild; hook power events [P/H]; E-LC-4 |
| Fast user switching / lock / RDP | WTS disconnect reasons [C, S3] | Streams closed | Suspend and resume |
| Add endpoint during playback | `OnDeviceAdded` | New candidate | Do not auto-add unless saved selection; UI offers |
| Remove endpoint during playback | as USB/BT | Only that pipeline faults | Others untouched |
| Capture source failure | capture client error; process-loopback client invalid | Canonical stream stops | Renders continue on silence (underrun policy); capture recovers independently; UI shows "capture lost" |
| Windows default format changes during loopback (fallback B) | `DEVICE_INVALIDATED` on capture client | capture dies | Re-open; canonical format may change -> re-init downstream converters |

### 3.5 Recovery state machine (per endpoint pipeline)

States: `Absent` (not enumerated) -> `Ready` (ACTIVE, not started) -> `Opening` (activate, `Initialize`, `SetEventHandle`, session events) -> `Priming` (fill initial buffer to target fill) -> `Running` -> `Stalled` (watchdog) -> `Recovering(backoff n)` -> `Faulted(permanent: needs user)` -> `Disposing` -> `Disposed`.

| From | Event | To | Action |
|---|---|---|---|
| Absent | ACTIVE + selected | Opening | schedule |
| Ready | user start | Opening | |
| Opening | success | Priming | register `IAudioSessionEvents` |
| Opening | `DEVICE_IN_USE` | Recovering(exclusive) | slow retry |
| Opening | `UNSUPPORTED_FORMAT` x3 | Faulted(format) | surface to user |
| Priming | buffer ready | Running | `Start()` |
| Running | no event for 3 periods | Stalled | count; try timer-mode |
| Stalled | resumes | Running | |
| Stalled | K stalls or blocked call | Recovering | abandon client if `Stop` hangs |
| Running/Stalled | `DEVICE_INVALIDATED`, `RESOURCES_INVALIDATED`, session disconnect | Recovering(reason) | release all interfaces; wait for ACTIVE |
| Recovering | backoff elapsed and ACTIVE | Opening | new `IAudioClient` every time |
| Recovering | n attempts exceeded or user disable | Faulted / Absent | stop retrying; wait for next device event |
| any | user remove / app exit | Disposing | graceful stop |

Backoff [P]: 250 ms, 500 ms, 1 s, 2 s, 4 s, then 5 s cap, +/-20% jitter, reset after 30 s of continuous Running. Event-driven retry (device became ACTIVE) overrides the timer once. Max attempts per reason are configurable; `Faulted` does not remove the endpoint from the UI.

Supervisor [P]: a single supervisor loop (dedicated thread or `Channel<DeviceEvent>` consumer) owns all state transitions and all COM activation; render threads only report faults (atomic flag + event) and exit; the supervisor never blocks on a render thread longer than a join timeout.

### 3.6 Graceful cleanup and ownership

Order per pipeline [P], with COM ownership documented in code: (1) signal stop event; (2) render thread ramps to silence (about 10-20 ms), calls `Stop()` and `Reset()` in `try/catch` (failures expected when the device is gone), exits MMCSS (`AvRevertMmThreadCharacteristics`); (3) supervisor joins with timeout (e.g. 2 s); on timeout the client is abandoned and logged; (4) unregister session events, release `IAudioRenderClient`, `IAudioClock`, `IAudioSessionControl`, `IAudioClient` deterministically on the thread/apartment that created them; (5) close event handles. `SetEventHandle` must be called before streams are released or the engine may wait "several seconds" for a handle [C, S7]. NAudio's `WasapiPlayer` does the best-effort stop/reset swallowing `AUDCLNT_E_DEVICE_INVALIDATED` in teardown (source, S6) and raises `PlaybackStopped` with the exception.

Unregister the notification callback outside any callback; never release the last reference of an MMDevice object inside one [C, S1].

### 3.7 Acceptance scenarios for "5 endpoints, 1 fails, 4 continue"

| Test | Method | Pass |
|---|---|---|
| Fault injection | Test hook raises `DEVICE_INVALIDATED` in pipeline k | Others' underrun/glitch counters unchanged; k enters Recovering |
| Unplug USB | physical (PENDING HARDWARE VERIFICATION) | same |
| BT off | physical (PENDING HARDWARE VERIFICATION) | same |
| Disable in Device Manager (admin, user performs) | manual | same |
| Audiosrv restart | manual, affects all | All recover within bounded time; no deadlock (E-LC-3) |
| Sleep/resume | manual | All rebuild (E-LC-4) |

## 4. Risks and mitigations

| Risk | Mitigation |
|---|---|
| Deadlock by calling into audio stack in a callback | Queue-only callbacks; lint rule/test; code review checklist |
| Hanging `Stop()`/`GetBuffer` on a dying BT device | Per-pipeline thread; join timeout; abandon client |
| Event storms | Debounce 250-500 ms; coalesce per endpoint |
| Recovery loops hammering a flapping device | Exponential backoff, reset only after stable run |
| Capture and render recover out of order | Supervisor sequences capture first, renders prime from silence |
| Callback registration lost after Audiosrv restart | Heartbeat check (periodic cheap enumerator call on supervisor); re-register on failure |
| Session-disconnect reasons misread | Log reason + HRESULT; unit-test table mapping |

## 5. Recommendation and confidence

Implement exactly the supervisor + per-endpoint state machine above; callbacks enqueue only; recovery per Microsoft's specific-device guidance. **Confidence 85%** for the structure; 60% for sleep/resume and Audiosrv-restart specifics until E-LC-3/4 are run.

## 6. Open questions / experiments

| ID | Question | Method |
|---|---|---|
| E-LC-1 | Exact event sequences for USB unplug, BT connect/disconnect, default change, rename (order, count, latency) | Event logger PoC; PENDING HARDWARE VERIFICATION |
| E-LC-2 | Does `DEVICE_STATE_DISABLED` via Sound settings keep a Sonicast stream alive (as documented)? | Disable while running |
| E-LC-3 | Audiosrv restart: behaviour of enumerator, callback registration, clients | `Restart-Service Audiosrv` by the user in an admin shell; PENDING |
| E-LC-4 | Sleep/resume: which HRESULTs, how long until BT/USB endpoints are ACTIVE again | Sleep cycle; log |
| E-LC-5 | Stop/Reset on a vanished device: how long can calls block? | Unplug during stream; time calls |
| E-LC-6 | Behaviour of loopback/process-loopback capture on default change and format change | See FEEDBACK-PREVENTION E-FB-4 |
| E-LC-7 | Is `OnSessionDisconnected` delivered reliably before the first failing call for each reason? | Log ordering |

## 7. Sources

- S1 Microsoft Learn, "IMMNotificationClient" (2024-02-22). https://learn.microsoft.com/en-us/windows/win32/api/mmdeviceapi/nn-mmdeviceapi-immnotificationclient
- S2 Microsoft Learn, "Recovering from an Invalid-Device Error" (2025-03-11). https://learn.microsoft.com/en-us/windows/win32/coreaudio/recovering-from-an-invalid-device-error
- S3 Microsoft Learn, "IAudioSessionEvents::OnSessionDisconnected" (2024-02-22). https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessionevents-onsessiondisconnected
- S4 Microsoft Learn, "DEVICE_STATE_XXX Constants" (2021-01-06). https://learn.microsoft.com/en-us/windows/win32/coreaudio/device-state-xxx-constants
- S5 Microsoft Learn, "Device Events" (2025-03-11). https://learn.microsoft.com/en-us/windows/win32/coreaudio/device-events
- S6 NAudio source: `MMDeviceNotificationClient.cs`, `WasapiPlayer.cs`, NAudio.Wasapi 3.3.0 XML docs. https://github.com/naudio/NAudio (main, read 2026-12-12)
- S7 Microsoft Learn, "IAudioClient::Initialize" (2025-09-05). https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-initialize
- S8 Microsoft Learn, "Low Latency Audio" (2025-03-26). https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/low-latency-audio
- S9 Microsoft Learn, "Endpoint ID Strings" (2026-08-27). https://learn.microsoft.com/en-us/windows/win32/coreaudio/endpoint-id-strings
- Cross-references: [ENDPOINT-ABSTRACTION.md](ENDPOINT-ABSTRACTION.md), [FEEDBACK-PREVENTION.md](FEEDBACK-PREVENTION.md), [MULTI-DEVICE-RENDERING.md](MULTI-DEVICE-RENDERING.md), [AUDIO-CAPTURE.md](AUDIO-CAPTURE.md).
