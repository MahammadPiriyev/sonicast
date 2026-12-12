# Existing Solutions (Phase 01, Workstream C)

> Status: desk research, 2026-12-12. No product was installed or measured. **No resource-use figures are given,
> because no verified measurements were found or taken.** Statements come from official pages or repositories, which
> are mostly the vendors' own claims. Repository metadata (stars, commits) is as displayed on 2026-12-12.

## 1. Scope

This file covers tools that play the same Windows audio on several outputs, or that route audio between endpoints:
- built-in Windows features,
- virtual-driver products,
- open-source user-mode projects,
- LE Audio and Auracast options.

It evaluates them on:
- maximum outputs, Bluetooth and mixed-device support, multiple analog outputs and USB;
- sync and automatic latency compensation;
- lifecycle handling;
- driver needs, installation and user experience;
- licence and maintenance.

Network streaming tools (SoundWire-type PC-to-phone streaming) are out of scope: network streaming is a project
non-goal.

## 2. Key findings

1. **Multi-output from loopback capture without a driver is not novel.** At least eight small open-source Windows
   projects on GitHub do it. Several have:
   - per-output delay: WaveSync, SyncCast, Dual Audio, rausNT/audio-mirror-windows;
   - drift handling: AudioMirror, SoundSync;
   - **microphone-based automatic latency calibration**: SoundSync, Multi-Out Audio.

   SyncCast already treats the captured endpoint as a "Native Source". **Sonicast must not claim to be first or only.**
2. **The mature options are driver-based mixers.** VoiceMeeter Banana has 3 physical outputs and Potato has 5
   (official pages). They offer a "Physical Output Synchronization Delay" setting and per-channel EQ delay, but no
   documented automatic or acoustic latency compensation. They are donationware, and installing them needs
   administrator rights and a reboot.
3. **Windows "Shared audio" exists.** It is limited to **two Bluetooth LE Audio accessories**, on PCs whose hardware
   supports LE Audio broadcast. It became generally available in May 2026 for 24H2 (26100.8522+), 25H2 and 26H1,
   after an Insider preview in October 2025. While it is active, other Bluetooth audio inputs and outputs are
   unavailable. It does not cover classic A2DP, wired outputs or mixed devices.
4. **"Listen to this device"** (Windows 7 and later) renders one capture endpoint to one chosen output. It is a single
   extra output. Its sync or drift handling is not documented.
5. **Most open-source multi-output projects are very young.** They have 0 to 9 stars, 5 to 85 commits, and often no
   dated releases. Their sync quality is self-reported. None of them publishes acoustic measurements that we could
   find.

## 3. Evaluation table

Legend:
- "n.s." means not stated on the official page.
- "Driver" means it installs a kernel audio driver.
- All sync claims are the vendors' or authors' statements, **not verified**.

| Tool | Status / licence | Max outputs | Bluetooth / mixed / multi-AUX / USB | Sync features | Auto latency comp. | Driver | Notes |
|---|---|---|---|---|---|---|---|
| **VoiceMeeter Standard** (VB-Audio) | v1.1.3.0, SEP 2026; donationware | 2 physical (A1, A2) + virtual | Any Windows endpoint via MME/WDM/KS/WaveRT; ASIO on A1 only | "Physical Output Synchronization Delay" setting | n.s. | Yes (virtual I/O) | Mixer UI, steep learning curve **[HYP]** |
| **VoiceMeeter Banana** | Package v2.1.3.0, SEP 2026; donationware | 3 physical / 2 virtual | Same | Sync delay setting; per-channel EQ delay | n.s. | Yes; admin install + reboot | DSP rate set by A1 (documented for Potato) |
| **VoiceMeeter Potato** | v3.1.3.0, SEP 2026; donationware | 5 physical / 3 virtual | Same | Same | n.s. | Yes | |
| **VB-CABLE** | Driver Pack46, NOV 2026; A+B and C+D packs DEC 2026; donationware | n/a (a virtual cable) | n/a | n/a | n/a | Yes; admin + reboot | A building block, not a multi-output tool |
| **Virtual Audio Cable (VAC)** + **Audio Repeater** (Muzychenko) | Commercial (purchase page); versions not stated on the main page. Repeater: MME 1.61.0, KS 1.90.0 | Repeater copies one input to one output; run multiple instances | Any endpoint (MME); KS mostly for VAC endpoints | The MME repeater has "tens or hundreds of milliseconds" of buffering latency (official page) | n.s. (drift handling not described) | Yes (VAC) | |
| **Windows "Listen to this device"** | Built in since Windows 7 | 1 extra output per capture device | Any endpoint | None documented | No | No | Microsoft engineering blog (2009). The capture monitor "uses only publicly documented APIs". |
| **Windows Stereo Mix** | Driver-provided capture input; availability depends on the driver | n/a (a capture source) | n/a | n/a | n/a | OEM driver | Often missing. WASAPI loopback is the modern alternative (Audacity docs). |
| **Windows 11 Shared audio** | GA rollout (Tech Community, 2026-05-26) | **2** LE Audio accessories | LE Audio broadcast only; other Bluetooth audio unavailable while active | Delegated to LE Audio broadcast; no sync statement | n/a | No (OS feature; needs PC LE Audio broadcast support) | Not A2DP, not wired |
| **Audio Router** (audiorouterdev) | GPL-3.0; v0.10.2; 3.7k stars; 141 open issues; few commits; last-commit date not shown | Duplication "to multiple devices" (since 0.7) | Per-app routing | None | No | No (requires admin) | Duplication "reportedly fails" with differing channel configurations (repository's known issues) |
| **Synchronous Audio Router** (eiz) | GPL-3.0 (driver MIT); 0.14.0 Microsoft-signed | DAW/ASIO-centred routing | Via ASIO | Low-latency routing into a DAW | No | Yes | Aimed at DAW users, not consumer multi-output |
| **CheVolume** | Listed as discontinued (AlternativeTo); no official site found | n/a | Per-app routing | n.s. | n.s. | n.s. | Low-confidence status |
| **WaveSync** (Indal-Singh) | MIT; v1.1.1; 9 stars; 5 commits | n.s. | Bluetooth / USB / HDMI claimed | Manual delay 0 to 500 ms; C++ engine with SPSC rings | No | No | C++/.NET 9 WPF |
| **SoundSync** (KasunRocz) | MIT; developer preview; 6 stars; 85 commits | Up to 16 | Wired / USB / HDMI / Bluetooth claimed | Fill-level drift correction (clamped resampling); modes | **Yes: microphone click calibration**. "Synchronized" mode uses Windows-reported latency, which it labels estimated. | No | Rust + Tauri. README lists hot-plug, sleep and Bluetooth profile switch as unverified. |
| **AudioMirror** (MrMarioo) | MIT; 0 stars; 5 commits | "Any number" | n.s. | "LatencyGuard" trims buffer >250 ms back to ~80 ms; faster devices may underrun | No | No | C#/.NET 8, NAudio, MF resampler |
| **SyncCast** (kishore1035) | GPL-3.0; 0 stars; 8 commits | n.s. | n.s. | Delay 0 to 1000 ms with gradual changes; drift diagnostics; **native-source concept** | Manual (880 Hz pulse wizard) | No | C#/.NET 8, WPF, NAudio 2.2.1 |
| **Multi-Out Audio** (SIDDHANTCOOKIE) | MIT; 0 stars; 10 commits | n.s. | Bluetooth focus | "Bounded buffer" against drift | **Yes: microphone click measurement** per device | No | Python; process loopback (single app) |
| **DualAudio** (Debanjan110d) | MIT (search summary) | 2 implied | n.s. | n.s. | n.s. | No | Rust; avoids routing back to the default device |
| **Dual Audio** (jere344) | v1.0.0 (search summary) | n.s. | Bluetooth alignment | Sync delay 0 to 2000 ms | No | No | |
| **audio-mirror-windows** (rausNT) | Search summary | 2 to 3 targets | USB soundbar mentioned | Per-output delay and gain | No | No | |
| **audio-multiout** (alan-r-henry) | Search summary | n.s. | n.s. | Uses engine `AUTOCONVERTPCM` for rate differences | No | No | Python |
| **Auracast USB transmitters** (for example Avantree DG60 Aura and C82 Aura; Feasycom FSC-BP401) | Commercial hardware | Broadcast to multiple Auracast receivers (vendor claims) | Auracast receivers only | Standard broadcast; C82 lists "50–80 ms" latency (**vendor claim**) | n/a | USB audio device | A hardware alternative for one-to-many LE Audio |

## 4. Differentiation opportunities (not "first" claims)

1. **Rigour and transparency of sync:**
   - a documented controller (DLL plus low-bandwidth loop) with reported drift in ppm, residual offset and re-lock
     counts;
   - every latency labelled measured, estimated or user-calibrated;
   - acoustic calibration that reports the spread over repetitions.

   We found no comparable project that publishes measured sync results.
2. **Lifecycle robustness at N endpoints:**
   - per-output fault isolation;
   - automatic re-sync after reconnect or profile switch;
   - explicit handling of the native source endpoint (§5.4 of `SYNCHRONIZATION.md`);
   - capacity failures reported clearly.

   The young projects list these as unverified or do not mention them.
3. **Driverless, lightweight and permissively licensed, with published benchmarks.** Measured CPU and memory per
   output against N would come from the test plan in `PERFORMANCE-AND-SCALABILITY.md`. VoiceMeeter and VAC need
   drivers. Some open alternatives are GPL. The licence decision is open (O-008).

Weaker or uncertain differentiators include "mixed Bluetooth + wired", "multi-output" and "mic calibration". Others
already claim all three.

## 5. Risks and mitigations

| Risk | Mitigation |
|---|---|
| Overlap with existing open-source projects reduces novelty | Differentiate on measured quality, robustness and documentation, not on features. Credit prior art. |
| Windows Shared audio expands (more devices, classic Bluetooth) | Track Windows releases. Sonicast's value stays in mixed and wired endpoints. |
| The status of fast-moving GitHub projects changes | Re-verify before any public comparison |

## 6. Recommendation and confidence

- Position Sonicast as a **measured, robust, lightweight** multi-output engine, not as a new category.
- Avoid comparative performance claims until there are side-by-side measurements using the method in
  `ACADEMIC-POTENTIAL.md` §7.
- Confidence: **medium**. Listings are incomplete, and the claims are self-reported.

## 7. Open questions

- E1: Are there newer or more mature multi-output projects (for example on other forges, or in commercial apps)? A
  wider search is needed before release.
- E2: Measure VoiceMeeter's sync-delay feature and one open-source competitor acoustically, as baselines (needs
  hardware and maintainer approval to install third-party drivers on a test machine).
- E3: Does Windows Shared audio offer any API for third-party apps?

## 8. Sources (accessed 2026-12-12)

- VoiceMeeter: https://vb-audio.com/Voicemeeter/index.htm ; Banana: https://vb-audio.com/Voicemeeter/banana.htm ; Potato: https://vb-audio.com/Voicemeeter/potato.htm
- VB-CABLE: https://vb-audio.com/Cable/
- VAC: https://vac.muzychenko.net/en/ ; Audio Repeater: https://vac.muzychenko.net/en/repeater.htm
- Windows Insider blog, "Extending Bluetooth LE Audio on Windows 11 with shared audio (preview)", 2025-10-31: https://blogs.windows.com/windows-insider/2025/10/31/extending-bluetooth-le-audio-on-windows-11-with-shared-audio-preview/
- Windows OS Platform blog, "Share the moment: listen together with shared audio", 2026-05-26: https://techcommunity.microsoft.com/blog/windowsosplatform/share-the-moment-listen-together-with-shared-audio/4522401
- L. Osterman, "Capture Monitor (aka Listen to…)", 2009 (archived MS blog): https://learn.microsoft.com/en-au/archive/blogs/larryosterman/a-few-of-my-favorite-win7-sound-features-capture-monitor-aka-listen-to
- Audacity manual, recording computer playback: https://manual.audacityteam.org/man/tutorial_recording_computer_playback_on_windows.html
- Audio Router: https://github.com/audiorouterdev/audio-router
- Synchronous Audio Router: https://github.com/eiz/SynchronousAudioRouter
- CheVolume listing: https://alternativeto.net/software/chevolume/about
- WaveSync: https://github.com/Indal-Singh/WaveSync
- SoundSync: https://github.com/KasunRocz-Softwares/SoundSync
- AudioMirror: https://github.com/MrMarioo/AudioMirror
- SyncCast: https://github.com/kishore1035/SyncCast
- Multi-Out Audio: https://github.com/SIDDHANTCOOKIE/multi-out-audio
- DualAudio: https://github.com/Debanjan110d/DualAudio (search summary only)
- Dual Audio v1.0.0: https://github.com/jere344/dual-audio/releases/tag/v1.0.0 (search summary only)
- audio-mirror-windows: https://github.com/rausNT/audio-mirror-windows (search summary only)
- audio-multiout: https://github.com/alan-r-henry/audio-multiout (search summary only)
- Bluetooth SIG, Auracast Transmitter Recommendations: https://www.bluetooth.com/wp-content/uploads/2022/10/Auracast-Transmitter_Recommendations.pdf (search summary)
- Avantree C82 Aura: https://avantree.com/products/c82-aura-hearing-aids-usb-auracast-audio-adapter (vendor claims; search summary)
- Nordic / Feasycom FSC-BP401: https://nordicsemi.com/Nordic-news/2024/12/Shenzhen-Feasycom-FSC-BP401-Bluetooth-Audio-Transmitter-employs-nRF5340-SoC (search summary)
