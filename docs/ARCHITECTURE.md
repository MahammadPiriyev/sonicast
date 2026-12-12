# Sonicast Architecture

Sonicast is cross-platform by design and Windows-first in implementation. The Windows CLI runs the Phase 02 audio path against the platform-independent Core introduced in Phase 02B. [Decisions](DECISIONS.md) · [Phase 02B](phases/PHASE-02B.md)

## Project boundaries

| Project | Target | Responsibility |
|---|---|---|
| `Sonicast.Core` | `net10.0` | Audio contracts, tone source, bounded broadcast ring, channel mapping, gain, endpoint pipelines, routing rules, lifecycle and diagnostics |
| `Sonicast.Audio.Windows` | `net10.0-windows` | WASAPI endpoint discovery, metadata and notifications, process and endpoint loopback, render clients, format conversion and probes, COM ownership and MMCSS |
| `Sonicast.Cli` | `net10.0-windows` | Selects the backend and wires the source, sinks, and endpoint events into the engine |
| `Sonicast.Desktop` | `net10.0-windows` | Avalonia views and MVVM, desktop lifetime, local preferences, calibration and a Windows audio-session host |
| `Sonicast.Core.Tests` | `net10.0` | Portable unit tests and synthetic integration tests |
| `Sonicast.Audio.Windows.Tests` | `net10.0-windows` | Deterministic Windows backend and CLI tests, plus opt-in non-audible WASAPI device tests |
| `Sonicast.Desktop.Tests` | `net10.0-windows` | ViewModel, settings, session ownership and synthetic engine integration tests |

Each host references Core and its selected backend. Backends reference Core for `IAudioSource`, `IFrameWriter`, `IRenderSink`, `IEndpointCatalog`, `IEndpointEvents`, and the associated value types. Core has no package or project dependency on a backend. Future PipeWire and Core Audio hosts can use those contracts and document differences in capabilities and scheduling when their backends are designed.

## Desktop session boundary

The ViewModel uses a desktop audio contract for discovery and playback. The Windows host validates current endpoints with Core routing rules, verifies native output roles and creates WASAPI adapters behind that contract. A dedicated control thread owns the shared CLI/Desktop engine lease, endpoint event subscription and engine from startup through cleanup. Endpoint and power callbacks post events to this thread. Capture and render processing stay on their existing threads.

The UI publishes an immutable set of requested outputs, individual gains, master gain and reconnect policy. Each pipeline applies its latest gain with a short block ramp before the limiter. A capture adapter publishes a scalar interval peak without copying samples or allocating on the capture thread. The control thread publishes immutable snapshots for diagnostics and lifecycle status. The UI polls during a session and refreshes the idle catalog on debounced Windows notifications.

The desktop process has a separate named activation signal and single-instance mutex. `%LOCALAPPDATA%\Sonicast\desktop.json` stores desktop preferences and window placement with atomic replacement. Both hosts use the existing calibration profile format and directory, including its endpoint fingerprint and evidence checks.

## Desktop interface and volume model

The desktop window is a single screen: the source, the playback devices and one Start/Stop control with the master level. Synchronization, buffer, per-device trims, calibration profiles and diagnostics sit under Settings > Advanced. Control themes, design tokens and icons live in `src/Sonicast.Desktop/Themes`; the Fluent theme remains only as a fallback for text and number inputs.

Three volume levels stay separate. The device slider is the Windows endpoint volume and mute, read and written through `IEndpointVolume` (IAudioEndpointVolume). Writes carry a per-instance event context, so their own notifications are ignored and only external changes (mixer, keyboard keys, hardware controls) update the row. Updates are marshalled to the UI thread under a guard that prevents writing them back. The Sonicast level per device and the master level are software gains applied by the render pipelines. When Windows exposes no endpoint volume, the row shows the Sonicast level instead of an invented value. Per-device meters read the endpoint peak meter (IAudioMeterInformation) on the existing 50 ms UI timer, only while a session runs and the window is visible. Volume controls are opened for present endpoints and released when an endpoint leaves the active state, its row is dropped or the window model is disposed.

## Device lifecycle

An attachment opens a fresh render client, binds an independent ring cursor and admits its timing plan only if the existing ring budget can hold it. Existing readers adjust toward the new synchronization targets through the bounded rate controller. Detaching an output signals its thread and retires the client on the control thread after the render call has returned. The capture generation survives even when all selected outputs are temporarily absent. A protected Windows default is muted as soon as its ID is reported and its managed stream is retired. Newly opened streams start at zero gain until native roles are verified again.

The Windows supervisor enumerates on topology changes and before reopening an output so calibration is checked against current format, transport and age. Retries use 250 ms, 500 ms, 1 s, 2 s and 4 s delays before waiting for a new availability event or a user retry. A stable 30-second period resets the failure budget. Capture faults and suspend/resume can replace the capture generation. The supervisor retains the session lease while waiting for drivers to release an older generation.

## Endpoints and audio path

The routable unit is an independently addressable render endpoint. The backend supplies endpoint identity, friendly name, state, native-output status, optional physical grouping, and mix format. Core treats the ID as an opaque routing key. Several headphones on a passive splitter share one endpoint. An unknown transport remains usable. Windows keeps its MMDevice roles, form factor, and container metadata in its backend. [Endpoint research](research/ENDPOINT-ABSTRACTION.md)

```text
Capture source → interleaved float32 → bounded single-writer broadcast ring
                                           ├→ reader → channel map / gain → output A
                                           ├→ reader → channel map / gain → output B
                                           └→ reader → channel map / gain → output N
```

The capture source owns its capture loop. Each endpoint pipeline uses its own render thread and read cursor. A slow reader drops old frames independently, and the writer never waits. A stalled, failed, or invalidated output faults its pipeline independently. The desktop supervisor can reacquire that output. The ring stores frames without timestamps. Device timing samples pair a playback position with a monotonic host timestamp in `Stopwatch` ticks. The reported drift and WASAPI stream latency are estimates.

Windows uses shared-mode, event-driven WASAPI sessions and negotiates format conversion in the backend. The render-thread preparation hook lets the sink register with MMCSS on its owning thread, and the sink releases the registration during stop on that same thread. Notification handlers enqueue work from system callbacks. The CLI consumes it on its control thread. [Device lifecycle research](research/DEVICE-LIFECYCLE.md)

## Mirror Mode

Mirror Mode is the current Windows routing mode. The OS and source applications retain ownership of native playback. Sonicast captures eligible audio and renders copies on the selected targets. It supports process loopback excluding Sonicast's own process tree on Windows build 20348 or later, and loopback of a selected endpoint. Tone generation is available to test outputs independently of capture.

- **R1:** Endpoint loopback cannot render into its captured endpoint. The router validates the target list and the engine independently checks source identity before opening each sink.
- **R3/R5:** Process loopback blocks the native output by default. Windows maps its Console and Multimedia defaults to the native set. The CLI warns when `--allow-native` permits a duplicate and rechecks native routes when defaults change. A running target that becomes native is muted unless explicitly allowed. A failed read of defaults preserves the current mute state.
- **R7/R8:** The Windows CLI keeps the single-instance guard and starts capture before render pipelines start playing.

The native path bypasses the engine's pipeline. Sonicast controls its own copies, including their gain and buffering. Applications may route audio directly to a non-default endpoint, so the default-output rule is not a guarantee against every duplication topology. Bluetooth and AUX were heard together with a latency difference in the tested configuration. [Phase 02 observations](phases/PHASE-02.md#9-physical-hardware-validation)

## Future Managed Mode

Managed Mode would give Sonicast ownership of every selected audible output. The input may come from a Sonicast-owned producer or a backend-controlled capture route. For existing application playback, the backend must prove that the original path is isolated or inaudible and that the capture cannot include the engine's own render streams. A usable capture API alone does not establish isolation.

| Platform | Candidate integration and limits |
|---|---|
| Windows | Existing loopback captures audio without redirecting the original output. An opt-in dedicated source endpoint is a candidate isolation path. A virtual audio driver would be a separate product and installation decision. [Process loopback](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/) · [Virtual audio devices](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/virtual-audio-devices) |
| Linux | Evaluate a PipeWire virtual sink or explicit graph routing. WirePlumber policy controls stream targeting and whether routes persist. Check access to the relevant nodes and whether the session policy permits moving and restoring the selected streams. [WirePlumber linking policy](https://pipewire.pages.freedesktop.org/wireplumber/policies/linking.html) · [Stream restoration settings](https://pipewire.pages.freedesktop.org/wireplumber/daemon/configuration/settings.html) |
| macOS | Evaluate private Core Audio process taps and their mute behavior in an aggregate device. System-audio recording permission and OS support need runtime checks. Verify isolation for the chosen source set and cleanup on stop or failure. [Apple Core Audio taps](https://developer.apple.com/documentation/coreaudio/capturing-system-audio-with-core-audio-taps) |

A future backend would need explicit opt-in, capability and permission checks, isolation verification before render starts, and a record of every route it owns and changes. On stop or partial failure it should release capture and restore only routes it still owns, preserving subsequent user changes. Crash recovery must detect stale sessions and reconcile their changes or guide the user through recovery. The UI should expose whether the native output is controllable, why Managed Mode is unavailable, and whether a route needs restoration. Any virtual endpoint, permission elevation, or driver requirement needs a separate decision. Phase 02B changes no OS audio settings and creates no virtual endpoints.

## Synchronization

Faster outputs are delayed to align with the slowest, with per-endpoint calibration and drift correction (see Phase 04 below). Report measured acoustic values with the method and sample count alongside estimated software timing. [Synchronization research](research/SYNCHRONIZATION.md)

## Phase 03 production hardening

Session Start is one-shot, with explicit rollback for partial source/endpoint initialization. The source start gate and route exclusion rules still precede rendering. Endpoint stop runs on its owning render thread; fault/cleanup diagnostics are collected without interrupting the other clients. A stuck native thread is not force-disposed. Matching channel counts map in the render buffer in place, while different layouts keep separate scratch. All writes enforce finite samples and a −1 dBFS sample ceiling with no look-ahead. It is not a true-peak limiter.

The ring carries no per-frame timestamps. It now publishes the last completed block's exclusive frame position and monotonic host time. Endpoints expose optional backend render clock observations and software processing duration; process utilization/memory are sampled by the control thread. These are synchronization inputs, not measurements of audible timing. See [Phase 03](phases/PHASE-03.md).

## Phase 04 synchronization

Synchronization is opt-in. Each managed output observes its own backend render clock and follows a shared source-frame timeline through an independent fractional ring cursor. A bounded buffer-fill controller keeps latency near the configured target; sampled native timing is diagnostic, not an acoustic calibration. The producer does not wait on any endpoint. Manual delay profiles can compensate measured relative output lag without rewriting the captured stream. Native Mirror Mode playback is outside this controller. See [Phase 04](phases/PHASE-04.md).

Per endpoint the output path is: fractional ring read → gain and channel map → 1 ms look-ahead sample-peak limiter → final −1 dBFS clamp → device. The ring is sized before start for the largest admissible synchronized lag, with one overrun threshold shared by admission, control and reads. Each endpoint reports latency stages with evidence labels (Measured, Estimated, Calibrated, Unobservable); `low-latency` mode asks the Windows backend for a reduced shared-mode engine period per endpoint and falls back to the regular stream. Driverless Managed Mode is a workflow, not a routing change: the user sends audio to a silent endpoint and Sonicast captures it (D-045).
