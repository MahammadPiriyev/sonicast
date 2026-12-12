# SYNC-PRIOR-ART: how other systems synchronise or route multiple outputs

> Phase 04 research. Labels: **[DOC]**, **[SRC]**, **[COMMUNITY]**, **[HYP]**, **[PHYS]**. Sonicast's own approach is in [SYNCHRONIZATION.md](SYNCHRONIZATION.md). No code was copied; licenses are noted for reference only. Items marked UNVERIFIED were not fetched this session (from general knowledge; verify before relying).

## 1. Question / scope

Prior art for multi-output sync, buffering and routing; licenses; Bluetooth latency structure and LE Audio status on Windows.

## 2. Summary

- Every serious multi-output system either shares **one clock** (PipeWire graph, JACK) or **estimates and corrects drift between clocks** (Snapcast timestamps + resampling, PipeWire rate matching, PulseAudio combine with resampling) [S1-S5].
- Snapcast stamps each audio chunk with the time it was recorded and keeps client-server time via round-trip exchanges, assuming symmetric network latency [DOC, S5]. Playback happens at chunk timestamp + a fixed buffer; clients adjust by dropping/duplicating or stretching [UNVERIFIED, S5, community description S6].
- PulseAudio `module-combine-sink` plays one stream to several sinks, resamples per sink to keep them in sync, and is known to drift/glitch with Bluetooth [UNVERIFIED, S7; COMMUNITY].
- JACK needs one device master; additional ALSA devices are bridged with zita-ajbridge `zita-a2j/j2a`, which resamples adaptively to the JACK clock [UNVERIFIED, S8].
- VoiceMeeter and Audio Hijack route but provide per-output delay/latency settings by hand; neither claims acoustic alignment [UNVERIFIED, S9, S10].
- SysVAD is a driver *sample* for virtual endpoints, not a synchronisation product [DOC, S11].
- Bluetooth A2DP latency is codec + packetisation + controller + sink buffering; the OS sees none of it as acoustic latency (section 3.8).
- Windows LE Audio exists on supported hardware (22H2+, driver-dependent); native Auracast broadcast is limited as of the sources found [DOC/COMMUNITY, S12-S14].

## 3. Detailed findings

### 3.1 PipeWire
- Graph of nodes; one **driver** node (usually an audio device) wakes the graph each quantum, followers run in its cycle [DOC, S1 describes nodes/ports/links; driver/follower detail UNVERIFIED]. A follower with a different clock gets **rate matching** (adaptive resampling) via a DLL-controlled ratio to stay locked [UNVERIFIED, S2].
- Relevance: the best model for "slave endpoint clocks to a master clock with a resampler". Sonicast's adaptive reader is the same idea per endpoint (see SYNCHRONIZATION).
- License: MIT [UNVERIFIED, S3 repo]. Last activity: active (GitLab freedesktop) [UNVERIFIED].

### 3.2 PulseAudio module-combine-sink
- Combines several sinks into one virtual sink; each slave sink is fed through a resampler adjusting for clock drift; a latency offset can be set manually (`pactl set-port-latency-offset`) [UNVERIFIED, S7]. Community reports note drift and glitches with Bluetooth sinks [COMMUNITY, UNVERIFIED].
- License: LGPL-2.1-or-later [UNVERIFIED, S4].

### 3.3 JACK, zita-ajbridge, alsa_in/out
- JACK runs a single clock; `alsa_in/alsa_out` (JACK tools, resampling via libsamplerate) and zita-ajbridge connect extra soundcards, correcting drift with adaptive resampling and a DLL, at some added latency [UNVERIFIED, S8].
- License: JACK2 GPL-2+/LGPL-2.1+; zita-ajbridge GPL-3.0 [UNVERIFIED, S8].

### 3.4 Snapcast
- Server reads PCM, encodes into chunks with a timestamp "when this part of the stream was recorded" and sends over TCP; clients exchange Time messages and compute a server-client time offset assuming symmetric network latency [DOC, S5 binary protocol, fetched]. Clients play each chunk at server time + configured buffer (default hundreds of ms) [UNVERIFIED, S6]; per-client latency offsets are configurable [UNVERIFIED, S6].
- Relevance: "timestamp at capture, play at capture + fixed target" is the same principle as Sonicast's synchronized target latency; the large fixed buffer is the trade for robustness.
- License: GPL-3.0 [UNVERIFIED, S6 awesome-selfhosted listing]. Active project [UNVERIFIED].

### 3.5 VoiceMeeter
- Windows virtual mixer using the VB-Audio virtual driver; each hardware output has a **delay** setting (ms) users adjust by ear/measurement [UNVERIFIED, S9]. Proprietary, donationware [UNVERIFIED].

### 3.6 Audio Hijack
- macOS app by Rogue Amoeba using its own driver/ACE for app capture; routes to multiple outputs through a graph; no automatic acoustic alignment [UNVERIFIED, S10]. Proprietary.

### 3.7 Windows SysVAD
- Microsoft's virtual audio driver sample; shows WaveRT packet-size constraints and timestamp DDIs [DOC, S11 and S15 (Low latency page, fetched)]. License MS-PL in the Windows-driver-samples repository [UNVERIFIED].

### 3.8 Bluetooth latency
- A2DP chain: app buffer -> OS stream -> BT audio driver -> host encoder (SBC/AAC/aptX/LDAC) -> controller ACL buffers/retransmissions -> sink jitter buffer -> decoder -> DAC. Codec algorithmic delay and sink buffer vary by codec and device; SBC typical total tens to ~200 ms, aptX LL around 40 ms, LDAC/AAC higher [UNVERIFIED, community/vendor values; S16].
- Why the OS cannot report acoustic latency: the sink's jitter buffer, decoder and DAC are outside the host; A2DP has no standardised delay report in the common profile (AVDTP Delay Reporting exists but is optional) [UNVERIFIED, S17]. A host that reads `GetStreamLatency` sees only the host-side stream [DOC, S15]. So Sonicast labels it Estimated and relies on calibration (Calibrated).
- Bandwidth/scheduling limits for many BT sinks are covered in [BLUETOOTH-SCALABILITY.md](BLUETOOTH-SCALABILITY.md).
- LE Audio: isochronous channels with an explicit **presentation delay** negotiated between source and sink so multiple sinks render at the same instant [UNVERIFIED, S17 Bluetooth SIG spec]. Windows 11 22H2+ supports LE Audio with compatible hardware and drivers; native Auracast broadcast not generally available; "Shared audio (preview)" on select PCs [DOC S12, COMMUNITY S13, S14 (search-result summaries)]. Whether presentation delay is exposed to apps through WASAPI: not found [UNVERIFIED].

## 4. Risks and mitigations
| Risk | Mitigation |
|---|---|
| Treating community values as facts | Every number labelled; calibration over assumption |
| License contamination | No code from GPL projects; design only |
| Assuming LE Audio presentation delay is reachable | Treat as future; keep calibration path |

## 5. Recommendation and confidence

Keep the master-clock-plus-adaptive-resampling model (PipeWire-like) per endpoint, with a fixed target latency timestamped at capture (Snapcast-like), and treat BT acoustic latency as calibrate-only until the platform exposes presentation delay. Confidence: medium (design); medium-low on third-party details marked UNVERIFIED.

## 6. Open questions requiring hardware experiments
- Real BT latency of the maintainer's devices (acoustic calibration).
- Does any Windows LE Audio device expose a delay value via properties? Check endpoint property stores (read-only).

## 7. Sources (accessed 2026-12-12)
- S1 PipeWire overview. https://docs.pipewire.org/page_overview.html (fetched; no scheduling detail)
- S2 PipeWire rate matching. https://docs.pipewire.org/ (UNVERIFIED)
- S3 PipeWire repository. https://gitlab.freedesktop.org/pipewire/pipewire (UNVERIFIED)
- S4 PulseAudio. https://www.freedesktop.org/wiki/Software/PulseAudio/ (UNVERIFIED)
- S5 Snapcast binary protocol. https://github.com/snapcast/snapcast/blob/develop/doc/binary_protocol.md (fetched)
- S6 Snapcast repository. https://github.com/badaix/snapcast ; search summary
- S7 module-combine-sink. https://www.freedesktop.org/wiki/Software/PulseAudio/Documentation/User/Modules/#module-combine-sink (UNVERIFIED)
- S8 zita-ajbridge / JACK. https://kokkinizita.linuxaudio.org/linuxaudio/zita-ajbridge-doc/quickguide.html ; https://jackaudio.org (UNVERIFIED)
- S9 VoiceMeeter. https://vb-audio.com/Voicemeeter/ (UNVERIFIED)
- S10 Audio Hijack. https://rogueamoeba.com/audiohijack/ (UNVERIFIED)
- S11 SysVAD. https://github.com/microsoft/Windows-driver-samples/tree/main/audio/sysvad
- S12 Microsoft, check LE Audio support. https://support.microsoft.com/en-au/windows/hardware/bluetooth/check-if-a-windows-11-device-supports-bluetooth-low-energy-audio
- S13 Windows Insider shared audio. https://techcommunity.microsoft.com/blog/windowsosplatform/share-the-moment-listen-together-with-shared-audio/4522401
- S14 Forum report on Auracast. https://techcommunity.microsoft.com/discussions/windowsinsiderprogram/when-will-windows-11-natively-support-auracast-broadcasting/4510868
- S15 Low Latency Audio. https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/low-latency-audio (fetched)
- S16 A2DP codec latency (community). UNVERIFIED, no single source.
- S17 Bluetooth SIG specs. https://www.bluetooth.com/specifications/specs/ (UNVERIFIED)
