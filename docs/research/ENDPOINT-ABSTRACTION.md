# ENDPOINT-ABSTRACTION: preliminary render-endpoint model

> Phase 01 research, Workstream B. Design only (the C# sketch is not compiled and not a file in `src/`). Labels: **[C]** documented, **[P]** proposal, **[H]** engineering hypothesis, **[HW]** hardware-dependent, **[L]** local static observation (read-only registry/PnP queries on this PC on 2026-12-12; the PC has Realtek HDA via Intel SST, Intel SST Bluetooth offload, one paired AirPods Pro, USB EarPods history, HDMI/DP display audio), **[UNKNOWN]** needs an experiment. Personal data in observed names/IDs was removed.

## 1. Scope

The routing abstraction is a **Windows render endpoint** (`IMMDevice` in `eRender`), not a physical connector. This document defines the fields of the endpoint model, where each value comes from (OS-provided, inferred, runtime), identifier stability, container-based grouping, and optional transport classification. Pipeline behaviour: [MULTI-DEVICE-RENDERING.md](MULTI-DEVICE-RENDERING.md); events and recovery: [DEVICE-LIFECYCLE.md](DEVICE-LIFECYCLE.md); loop prevention using these identities: [FEEDBACK-PREVENTION.md](FEEDBACK-PREVENTION.md). Bluetooth and USB specifics: BLUETOOTH-SCALABILITY and USB-AND-MIXED-DEVICES (other workstreams).

## 2. Key findings

1. **The endpoint ID string is opaque, unique, and not durable across driver/OS updates.** Documented lifetime: tied to the device installation; changes on driver upgrade or uninstall/reinstall; unchanged across restarts; unchanged for a USB audio device unplugged and re-plugged [C, S1].
2. **Windows 11 24H2 (build 26100)+ adds `PKEY_AudioEndpoint_StableId`**, an opaque, case-sensitive string that "Windows attempts to preserve ... across operating system and audio driver updates"; may be absent (`VT_EMPTY`) and is not guaranteed forever [C, S2]. This PC (build 26300) qualifies; availability per endpoint is UNKNOWN (E-EP-1).
3. **Container ID reliably groups endpoints of one physical device**: PnP groups devnodes of a physical device; all devnodes of a container on a bus share the same ContainerID [C, S3]. Observed locally [L]: the AirPods A2DP "Headphones" endpoint and its two "Headset"/"Hands-Free" endpoints share one ContainerId; the built-in Realtek endpoints all share `{00000000-0000-0000-FFFF-FFFFFFFFFFFF}` (the non-removable/system container), so **do not treat that container as "one device"**.
4. **Transport classification is genuinely unreliable and must stay optional.** Observed [L]: the *active* AirPods A2DP endpoint on this PC is created by the **Intel SST Bluetooth-offload driver**, whose enumerator is `INTELAUDIO` and adapter name is "Intel(R) Smart Sound Technology for Bluetooth(R) Audio", **not** `BTHENUM`. `BTHENUM` appears only on stale entries from the inbox Microsoft A2DP driver. So an `EnumeratorName == "BTHENUM"` test would misclassify this headset as built-in.
5. **Bluetooth profile switching presents as endpoint state transitions**: while A2DP ("Headphones") is `ACTIVE`, the HFP "Headset"/"Hands-Free" endpoints are `NOTPRESENT` (state 4) [L, single snapshot]. Endpoint IDs differ per profile; the container ties them together.
6. **Windows keeps stale endpoints indefinitely**: 33 render endpoint registry entries exist on this PC, only 2 are `ACTIVE` (Realtek speakers and the AirPods A2DP endpoint) [L]. Enumeration for the target picker must use `DEVICE_STATE_ACTIVE`; persisted selections must survive `NOTPRESENT`/`UNPLUGGED` states.
7. The same physical headset has produced **different endpoint IDs via different driver paths** (inbox A2DP vs Intel SST offload) [L, inferred from device-name property; container for the stale entry not read]. Endpoint ID alone cannot track a Bluetooth headset reliably.

## 3. Detailed findings

### 3.1 Field catalogue (OS-provided / inferred / runtime)

| # | Field | Kind | Source (API / property) | Notes / label |
|---|---|---|---|---|
| 1 | `EndpointId` | OS | `IMMDevice::GetId` | Opaque; compare ordinal; never parse [C, S1, S4] |
| 2 | `StableId` | OS (optional) | `PKEY_AudioEndpoint_StableId` via `IPropertyStore` | Win11 24H2+; `VT_LPWSTR` or `VT_EMPTY`; case-sensitive; re-query mutable props after resolving [C, S2] |
| 3 | `FriendlyName` | OS | `PKEY_Device_FriendlyName`; also `PKEY_Device_DeviceDesc`, `PKEY_DeviceInterface_FriendlyName` (adapter) | e.g. "Speakers (XYZ Audio Adapter)"; identical adapters give identical names, unique IDs [C, S1, S5]. `GetValue` succeeds with `VT_EMPTY` if absent [C, S5] |
| 4 | `Flow` | OS | `eRender` from `EnumAudioEndpoints(eRender, ...)` | Sonicast routes render endpoints only |
| 5 | `Category` (form factor) | OS | `PKEY_AudioEndpoint_FormFactor` (`VT_UI4`, `EndpointFormFactor`: RemoteNetworkDevice, Speakers, LineLevel, Headphones, Microphone, Headset, Handset, UnknownDigitalPassthrough, SPDIF, HDMI, UnknownFormFactor) | [C, S6]. Observed [L]: Speakers=1, Headphones=3, Headset=5, display audio=9, adapter jacks=10 (unknown). Enum numeric values from headers (not re-fetched) |
| 6 | `JackSubType` | OS (optional) | `PKEY_AudioEndpoint_JackSubType` (output category GUID) | Listed in endpoint properties [C, S6]; usefulness UNKNOWN |
| 7 | `Transport` | **Inferred, optional** | `PKEY_Device_EnumeratorName`, adapter friendly name, FormFactor, container, driver INF | See 3.3. Never required for routing |
| 8 | `ContainerId` | OS | `PKEY_Device_ContainerId` (GUID) | Groups endpoints of one physical device [C, S3, S5]. Ignore the all-ones machine container for grouping [L] |
| 9 | `State` | OS | `IMMDevice::GetState`, `IMMNotificationClient::OnDeviceStateChanged` | `DEVICE_STATE_ACTIVE=1, DISABLED=2, NOTPRESENT=4, UNPLUGGED=8`; only ACTIVE can be opened [C, S7]. Registry-level values carry extra high bits (e.g. 0x22000004); mask with 0xF [L] |
| 10 | `IsDefault[role]` | OS | `GetDefaultAudioEndpoint(eRender, eConsole/eMultimedia/eCommunications)`; `OnDefaultDeviceChanged` | Three roles [C, S8] |
| 11 | `MixFormat` (rate, channels, bit depth, container, channel mask) | OS | `IAudioClient::GetMixFormat`; `PKEY_AudioEngine_DeviceFormat`; `IsFormatSupported` | Shared-mode engine format; changes when user edits Default Format [C, S9] |
| 12 | `OemFormat` | OS (optional) | `PKEY_AudioEngine_OEMFormat` | INF-provided default [C, S6] |
| 13 | `SupportsEventDriven` | OS (optional) | `PKEY_AudioEndpoint_Supports_EventDriven_Mode` | OEM-populated; do not trust blindly [C, S6] |
| 14 | `VolumeCaps` | OS | `IAudioEndpointVolume`: channel count, volume range (dB), step info, mute, `QueryHardwareSupport` | Read-only for Sonicast (rule R6) [C/H] |
| 15 | `EstimatedLatency` | **Inferred** | `IAudioClient::GetDevicePeriod` / `GetStreamLatency` (after Initialize) + transport priors | Always labelled **estimated**; BT priors belong to BLUETOOTH-SCALABILITY |
| 16 | `MeasuredLatency` | **Runtime** | Loopback/probe measurement (SYNCHRONIZATION) | Labelled **measured** with method, time, confidence |
| 17 | `BufferState` | Runtime | Ring cursor lag, `GetCurrentPadding`, drop/underrun counters | Written by audio thread via atomics; read by supervisor |
| 18 | `RenderSessionState` | Runtime | Pipeline state machine (see DEVICE-LIFECYCLE) | Idle, Opening, Priming, Running, Stalled, Recovering, Faulted, Disposed |
| 19 | `SyncState` | Runtime | Offset estimate, drift ppm, lock quality | Owned by synchronization workstream |
| 20 | `ErrorState` | Runtime | Last HRESULT, reason enum, retry count, next retry time | No exceptions as control flow on audio threads |
| 21 | `RoutingRole` | Sonicast-derived | Source/Native/Target/Excluded | See FEEDBACK-PREVENTION R3 |
| 22 | `UserSettings` | Persisted | enabled, gain, trim delay (ms), channel map, alias, last-seen | App config only |

Snapshot rule [P]: identity/capabilities (rows 1-14) are immutable records rebuilt on change events; runtime rows are produced as immutable snapshots by a supervisor reading atomics written by audio threads. The UI never touches live audio objects.

### 3.2 Identifier stability

| Event | Endpoint ID | StableId | ContainerId | Source / label |
|---|---|---|---|---|
| Reboot | unchanged | n/a (preserved) | unchanged | [C, S1] |
| USB unplug/replug, same port | unchanged | n/a | unchanged | [C, S1] ("USB audio device remains unchanged") |
| USB device moved to different port | UNKNOWN | UNKNOWN | UNKNOWN (devices lacking a serial number may be treated per port) [H] | Experiment E-EP-2 |
| Driver update / uninstall+reinstall | **changes** | "attempts to preserve" | unchanged [H] | [C, S1, S2] |
| OS feature update | may change | "attempts to preserve" | unchanged [H] | [C, S2] |
| Bluetooth disconnect/reconnect | UNKNOWN; endpoint goes `NOTPRESENT`/`UNPLUGGED`, entry persists [L] | UNKNOWN | unchanged (derived from device address) [H] | E-EP-3 |
| Bluetooth profile switch (A2DP <-> HFP) | different endpoints per profile [L] | UNKNOWN | **same container** [L] | E-EP-3 |
| Bluetooth driver path change (inbox A2DP vs Intel SST offload) | different endpoint IDs observed for what is presumably the same headset [L] | UNKNOWN | UNKNOWN for stale entry | E-EP-4 |
| HDMI/DP monitor swap on the same port | UNKNOWN; display endpoints appear/disappear with the sink name [L: several NOTPRESENT HDMI endpoints with different monitor names under one adapter] | UNKNOWN | UNKNOWN | E-EP-5 |
| Rename in Sound settings | unchanged [H]; `OnPropertyValueChanged` fires | unchanged | unchanged | E-EP-6 |

Re-match strategy for persisted selections [P]:
1. `StableId` equal (ordinal, case-sensitive) -> same endpoint.
2. else `EndpointId` equal.
3. else `ContainerId` (non-machine) + `Flow` + `FormFactor` unique among present endpoints -> propose match, ask user to confirm once.
4. else unmatched: keep the saved entry as "offline", never silently attach to a different device by name.
Persist all of {StableId?, EndpointId, ContainerId, FriendlyName, FormFactor, last-seen state}.

### 3.3 Container grouping and optional transport classification

Container grouping [P]: `PhysicalDeviceGroup = ContainerId` (when not all-zero/all-ones sentinel). A group may contain several endpoints: A2DP render, HFP render, HFP capture, etc. Rules:
- UI shows one device with one active profile endpoint; others are "inactive profile".
- Routing validation treats siblings as related for feedback checks (FEEDBACK-PREVENTION R4).
- Recovery policy: when the active endpoint of a group disappears and a sibling becomes ACTIVE, **do not auto-switch to the sibling**; HFP means mono narrow/wide-band speech quality [H, see BLUETOOTH-SCALABILITY]. Only notify.
- Sonicast must never open a *capture* stream on a Bluetooth headset endpoint (it would trigger the HFP profile) [H].

Transport classification (optional enum; `Unknown` is valid and fully routable) [P]. Observations from this PC [L]:

| Active/stale endpoint | Enumerator (`PKEY_Device_EnumeratorName`) | Adapter friendly name | FormFactor | Reading |
|---|---|---|---|---|
| Built-in speakers (Realtek) | `INTELAUDIO` | Realtek(R) Audio | 1 Speakers | built-in |
| Generic HDA speakers/headphones | `HDAUDIO` | High Definition Audio Device | 1/3 | built-in |
| HDMI/DP display audio (monitor names) | `HDAUDIO` | HD Audio Driver for Display Audio | 9 | Hdmi/DisplayPort |
| USB EarPods | `USB` | (device name) | 5 | Usb |
| Bluetooth via inbox A2DP | `BTHENUM` | (headset name) | 3 | Bluetooth |
| Bluetooth via Intel SST offload (**active**) | **`INTELAUDIO`** | Intel(R) Smart Sound Technology for Bluetooth(R) Audio | 3 / 5 | Bluetooth, only by adapter-name heuristic |
| Intel SST "Internal AUX Jack" | `INTELAUDIO` | same Intel SST adapter | 10 | stale/unknown |

Inference order [P/H]: (1) `EnumeratorName` in {`USB`, `BTHENUM`, `BTHLEAUDIO`, `HDAUDIO`, ...} -> direct class; (2) adapter friendly name contains "Bluetooth" -> Bluetooth (offload); (3) FormFactor 9/8 -> display/S-PDIF; (4) container non-machine + removable -> "External/Unknown"; (5) else Unknown. `BTHLEAUDIO` (LE Audio) is a hypothesis not seen on this PC (UNKNOWN, needs an LE Audio device). The enumerator key `{A45C254E-DF1C-4EFD-8020-67D146A850E0},24` is what the registry reading above reflects; in product code use `IPropertyStore` with `PKEY_Device_EnumeratorName`, never the registry (undocumented layout) [H].
An alternative richer path is the PnP parent chain/`DEVPKEY_Device_BusTypeGuid` of the adapter devnode (UNKNOWN reachability from an endpoint; E-EP-7).

## 4. C# record sketch (design only, not compiled)

```csharp
// Design sketch. Not part of the build. Names are provisional.

public enum EndpointFlow { Render }                    // capture endpoints are out of scope

[Flags]
public enum EndpointState                              // DEVICE_STATE_* masked with 0xF
{
    Active = 0x1, Disabled = 0x2, NotPresent = 0x4, Unplugged = 0x8
}

public enum EndpointCategory                           // PKEY_AudioEndpoint_FormFactor
{
    Unknown, RemoteNetwork, Speakers, LineLevel, Headphones, Headset, Handset,
    DigitalPassthrough, Spdif, DisplayAudio /* HDMI/DP */, Other
}

public enum TransportKind                              // inferred, optional
{
    Unknown, BuiltIn, Usb, Bluetooth, DisplayAudio, Spdif, Network, Virtual, Other
}

public enum TransportConfidence { None, Heuristic, EnumeratorName, Bus }   // how it was derived

public readonly record struct EndpointKey(string EndpointId, string? StableId);

public sealed record EndpointIdentity(
    EndpointKey Key,
    string FriendlyName,                // PKEY_Device_FriendlyName
    string? AdapterName,                // PKEY_DeviceInterface_FriendlyName
    EndpointCategory Category,
    Guid? JackSubType,                  // optional
    Guid? ContainerId,                  // null if absent or machine sentinel
    TransportKind Transport,            // Unknown is valid and routable
    TransportConfidence TransportBasis,
    string? EnumeratorName);

public sealed record EndpointFormatCaps(
    int MixSampleRate, int MixChannels, int MixBitsPerSample, bool MixIsFloat,
    uint ChannelMask,
    bool? SupportsEventDriven,          // OEM flag, may be null
    float? VolumeMinDb, float? VolumeMaxDb, float? VolumeStepDb,
    bool CanReadVolume, bool CanReadMute);

public enum DefaultRole { Console, Multimedia, Communications }

public sealed record EndpointInfo(
    EndpointIdentity Identity,
    EndpointState State,
    IReadOnlySet<DefaultRole> DefaultFor,
    EndpointFormatCaps? Format,         // null while not Active
    DateTimeOffset LastSeen);

public enum LatencyKind { Estimated, Measured }

public readonly record struct LatencyValue(TimeSpan Value, LatencyKind Kind, string Method, DateTimeOffset At);

public enum RenderSessionState
{
    Idle, Opening, Priming, Running, Stalled, Recovering, Faulted, Disposed
}

public sealed record EndpointRuntime(
    RenderSessionState Session,
    LatencyValue? Latency,              // always labelled Estimated or Measured
    int BufferFillFrames, long DroppedFrames, long Underruns,
    double? DriftPpm, bool SyncLocked,
    int? LastHResult, string? ErrorReason, int RetryCount, DateTimeOffset? NextRetryAt);

public enum RoutingRole { Source, Native, Target, Excluded }

public sealed record EndpointUserSettings(
    EndpointKey Key, bool Enabled, float GainDb, TimeSpan TrimDelay,
    string? ChannelMap, string? Alias);
```

## 5. Risks and mitigations

| Risk | Mitigation |
|---|---|
| Endpoint IDs change on driver update, losing user config | Persist StableId + container + form factor; re-match with confirmation |
| Transport misclassification (seen on this PC) | Optional enum with confidence; no behaviour depends on it except hints/priors |
| Machine-sentinel container grouping all internal devices | Treat all-zero/all-ones container as "no group" |
| Many stale endpoints | Filter to ACTIVE in picker; garbage-collect saved state only on user action |
| HFP/A2DP sibling confusion | Group by container; no automatic profile switching; no capture on BT endpoints |
| Registry-derived knowledge used by mistake | Product code uses documented property keys only |

## 6. Recommendation and confidence

Adopt "render endpoint" as the unit; key = (StableId when present, EndpointId always); group by container; classify transport optionally with a recorded basis; keep latency labels Estimated/Measured. **Confidence 80%** for the model; 60% for stability behaviour of BT endpoints until experiments run.

## 7. Open questions / experiments

| ID | Question | Method |
|---|---|---|
| E-EP-1 | Is `PKEY_AudioEndpoint_StableId` populated for built-in, HDMI, USB, BT (inbox and Intel SST) endpoints on build 26300? | Read property for all endpoints with a throwaway tool |
| E-EP-2 | USB device moved to another port: ID/StableId/Container change? | Needs a USB DAC/headset; PENDING HARDWARE VERIFICATION |
| E-EP-3 | BT disconnect/reconnect and A2DP<->HFP switch: which IDs persist? | Toggle AirPods connection; log IDs and states; PENDING HARDWARE VERIFICATION |
| E-EP-4 | Inbox vs Intel SST path: why two endpoint IDs, same container? | Compare ContainerId of stale endpoint entries |
| E-EP-5 | HDMI monitor swap: ID behaviour | Swap monitors on same port |
| E-EP-6 | Rename behaviour | Rename in Sound settings, observe `OnPropertyValueChanged` |
| E-EP-7 | Supported API path from endpoint to adapter bus type | Try `DEVPKEY_Device_BusTypeGuid` on parent devnode via CfgMgr32 |
| E-EP-8 | `BTHLEAUDIO` enumerator for LE Audio devices | Needs an LE Audio headset |

## 8. Sources

- S1 Microsoft Learn, "Endpoint ID Strings" (updated 2026-08-27). https://learn.microsoft.com/en-us/windows/win32/coreaudio/endpoint-id-strings
- S2 Microsoft Learn, "PKEY_AudioEndpoint_StableId" (updated 2026-08-27). https://learn.microsoft.com/en-us/windows/win32/coreaudio/pkey-audioendpoint-stableid
- S3 Microsoft Learn, "DEVPKEY_Device_ContainerId" (2023-02-28). https://learn.microsoft.com/en-us/windows-hardware/drivers/install/devpkey-device-containerid
- S4 Microsoft Learn, "IMMNotificationClient" (2024-02-22). https://learn.microsoft.com/en-us/windows/win32/api/mmdeviceapi/nn-mmdeviceapi-immnotificationclient
- S5 Microsoft Learn, "Device Properties (Core Audio APIs)" (2026-05-09). https://learn.microsoft.com/en-us/windows/win32/coreaudio/device-properties
- S6 Microsoft Learn, "Audio Endpoint Properties" (2026-08-27) and "PKEY_AudioEndpoint_FormFactor" (2021-01-06). https://learn.microsoft.com/en-us/windows/win32/coreaudio/audio-endpoint-properties , https://learn.microsoft.com/en-us/windows/win32/coreaudio/pkey-audioendpoint-formfactor
- S7 Microsoft Learn, "DEVICE_STATE_XXX Constants" (2021-01-06). https://learn.microsoft.com/en-us/windows/win32/coreaudio/device-state-xxx-constants
- S8 Microsoft Learn, "Device Events" (2025-03-11). https://learn.microsoft.com/en-us/windows/win32/coreaudio/device-events
- S9 Microsoft Learn, "IAudioClient::Initialize" (2025-09-05). https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-initialize
- [L] Local read-only queries on 2026-12-12: `Get-PnpDevice -Class AudioEndpoint` with `Get-PnpDeviceProperty`; `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render\*` (value names and numeric states only; device owner name and Bluetooth addresses intentionally omitted). Single snapshot; not a controlled experiment.
