# MULTI-DEVICE-COMPATIBILITY — Configuration compatibility matrix

Status: Phase 01 research (Workstream A). **Nothing in this matrix is physically verified.** There are no experimental observations yet. Classifications reflect documentation and inference only and must be revised after the hardware experiments listed in section 6. Evidence detail lives in WINDOWS-AUDIO.md, BLUETOOTH-SCALABILITY.md, MULTI-AUX.md, USB-AND-MIXED-DEVICES.md.

## 1. Scope
Every configuration in scope: BT-only, AUX-only, USB-only, heterogeneous, arbitrary N. Reference machine: laptop with one 3.5 mm combo jack, onboard Realtek speakers, HDMI/DP display audio, one Intel (USB-attached) Bluetooth radio with SST offload, one paired AirPods Pro. Core abstraction: **independently accessible render endpoint** (not connector or marketing category).

**Classification vocabulary and rule.** One label per row: DOCUMENTED CAPABILITY (Microsoft documentation establishes that the endpoints exist and can be rendered concurrently at API level), THEORETICALLY FEASIBLE (no documented blocker and architecture permits, but undocumented/unproven), HARDWARE DEPENDENT (depends on controller/driver/board/device), REQUIRES ADDITIONAL HARDWARE (impossible on the reference laptop without extra non-PC hardware; documented otherwise), REQUIRES SPECIAL DRIVER, NOT INDEPENDENTLY ADDRESSABLE, UNSUPPORTED, UNKNOWN. For composite rows the label follows the **least certain component**; extra hardware is listed in Prereqs.

## 2. Key findings
- 31 rows: **7 DOCUMENTED CAPABILITY, 7 THEORETICALLY FEASIBLE, 9 HARDWARE DEPENDENT, 3 REQUIRES ADDITIONAL HARDWARE, 0 REQUIRES SPECIAL DRIVER, 1 NOT INDEPENDENTLY ADDRESSABLE, 1 UNSUPPORTED, 3 UNKNOWN.**
- Every wired/USB/onboard/HDMI endpoint set is "documented" at the API level because each endpoint is an independent WASAPI target; **none** is documented as simultaneously playable across a specific hardware mix — hence nothing is "verified".
- All Bluetooth Classic multi-stream rows hinge on one undocumented behaviour: Windows driving >1 A2DP sink at once (BLUETOOTH-SCALABILITY.md). Only a community-quoted Windows 10 statement says no.
- Windows supports **one** Bluetooth radio; Classic piconet max is 7 active slaves; so 8+ Classic headphones via the inbox stack are UNSUPPORTED; more require external transmitters (USB UAC dongles).
- Splitters and distribution amps give one endpoint (NOT INDEPENDENTLY ADDRESSABLE).
- The one-jack laptop cannot do 2+ independent analog outputs without added USB sound cards.
- "Arbitrary N" has no documented Windows cap; practical caps (CPU, USB bandwidth, Bluetooth airtime) are UNKNOWN until PERFORMANCE-AND-SCALABILITY experiments.

## 3. Matrix
Abbreviations: Ind? = Windows exposes independently; Sim? = simultaneous playback documented (D) / plausible (P) / unknown (U) / no (N); Vol = independent volume feasibility (sw = Sonicast software gain always possible per output; hw = also OS/device volume); Val = required physical validation (V#/E# refer to section 6 experiments).

| # | Configuration | Ind? | Sim? | Hardware / driver prereqs | Transport limits, bandwidth, format | Sync challenge | Vol | Val | Classification |
|---|---|---|---|---|---|---|---|---|---|
| 1 | 2 BT headphones (Classic A2DP) | Yes: 1 endpoint per device (Win 11) | U (spec yes; Windows undocumented; Win10 community "no") | Radio + OEM driver; both support A2DP | ~15-25 % airtime each at SBC HQ [INF]; Windows picks codec | Different BT latencies; per-device delay + drift | sw (+ hw volume via AVRCP abs. volume [UNVERIFIED]) | E1, E8 | THEORETICALLY FEASIBLE |
| 2 | 3 BT headphones | Yes | U | as above | ~45-70 % airtime [INF] | as 1, grows | sw | E2 | THEORETICALLY FEASIBLE |
| 3 | 4 BT headphones | Yes | U (airtime marginal) | Controller quality, 3 Mbit/s EDR on all sinks | ~60-90 % airtime [INF]; Wi-Fi coexistence | as 1 | sw | E2, E3 | HARDWARE DEPENDENT |
| 4 | 5 BT headphones (extended target) | Yes | U (airtime ~75-115 % [INF]) | As 3; dongles (strategy 2) as fallback | At/above EDR capacity with SBC HQ | as 1 | sw | E2, E6 | HARDWARE DEPENDENT |
| 5a | 6-7 BT headphones via one radio | Yes (if linked) | U, implausible | piconet limit 7 shared with HID/other devices | exceeds airtime budget at HQ SBC [INF] | as 1 | sw | E2 | UNKNOWN |
| 5b | >=8 BT headphones via inbox stack | n/a | N: 7-slave piconet limit, single radio | USB dongles would be needed | n/a | n/a | n/a | E6 | UNSUPPORTED |
| 6 | Multiple BT speakers | Yes | U (same as 1/2) | Speakers must be A2DP sinks; speaker "stereo pairing"/TWS modes may hide a 2nd speaker behind one link [HYP] | Same airtime | Speaker DSP delays | sw | E1 | THEORETICALLY FEASIBLE |
| 7 | Mixed BT headphones + speakers | Yes | U | as 1/2 | as 1/2 | latency spread widest (speaker DSP vs headphones) | sw | E1 | THEORETICALLY FEASIBLE |
| 8 | Different BT profiles (A2DP-only, A2DP+HFP, LE Audio, mix of Classic and LE Audio) | Yes (Classic 1 unified endpoint; LE Audio device-set = 1 endpoint) | U; LE Audio + Classic coexistence unknown; Shared audio disables other BT endpoints [DOC] | OEM LE Audio drivers | HFP mode mono 8/16 kHz; Windows resamples [DOC] | profile switch causes glitches/latency jump | sw | E5, E7 | UNKNOWN |
| 9 | 2 independent analog outputs | Yes if on different adapters (e.g. jack + USB card) | D (API level) | Reference laptop: needs 1 USB sound card/DAC | USB: ~1.5 Mbit/s iso per stereo 48/16 [INF] | independent clocks; drift | hw+sw | V2 | REQUIRES ADDITIONAL HARDWARE |
| 10 | 3 independent analog outputs | Yes if 3 adapters | D (API) | 2 USB sound cards + jack (or 3 cards) | as 9; hub power | as 9 | hw+sw | V2 | REQUIRES ADDITIONAL HARDWARE |
| 11 | Multiple headphones on one splitter / distribution amp | **No**: 1 endpoint | n/a (same signal) | passive Y or powered amp | impedance paralleling [INF]; amp isolates | none (perfect sync) | amp knobs only; sw only for whole endpoint | A1 | NOT INDEPENDENTLY ADDRESSABLE |
| 12 | Multiple analog headphones via separate USB sound cards | Yes: one endpoint per card | D (API) | N USB cards; inbox UAC1/UAC2 | iso bandwidth per card; hub power | independent clocks | hw+sw | V2 | REQUIRES ADDITIONAL HARDWARE |
| 13 | Front + rear panel jacks (desktop board) | Driver-dependent: may mirror or be mutually exclusive [DOC topology] | P if driver exposes separate host pins; N if single host pin | Realtek multistream setting/board wiring; or inbox HD Audio driver [COMM] | same codec/clock (no drift between jacks if one codec stream) | none or minimal | sw (hw per endpoint if separate) | A4 | HARDWARE DEPENDENT |
| 14 | Multichannel card: independent stereo pairs | One multichannel endpoint **or** one endpoint per pair, driver-dependent | D/P (single stream, sample-synchronous) | Needs Sonicast "endpoint + channel set" abstraction [PROPOSAL]; shared mode <=8 ch (UAC2 inbox) | channel mask mapping; format fixed to mix format | none inside one endpoint | sw per pair only (endpoint volume = whole device) | A3 | HARDWARE DEPENDENT |
| 15 | Multiple interfaces with analog outputs | Yes (one or more endpoints per interface) | P | Class-compliant or vendor WDM driver; ASIO-only interfaces unusable | per-interface iso bandwidth; own clocks | drift between interfaces | hw+sw | V2, U1 | HARDWARE DEPENDENT |
| 16 | 2 USB headphones/headsets | Yes | D (API) | inbox UAC1/UAC2 | ~1.5 Mbit/s each; mic alt setting reserves bandwidth only when open [DOC-derived] | own clocks | hw+sw | U1 | DOCUMENTED CAPABILITY |
| 17 | 3 USB headphones/headsets | Yes | D (API) | as 16; ports/hub | as 16 | drift | hw+sw | U1 | DOCUMENTED CAPABILITY |
| 18 | 5 USB headphones/headsets | Yes if enumerated | P | root ports, powered hub, controller slots (UNKNOWN) | bandwidth first-come-first-served; hub TT bandwidth [DOC] | drift | hw+sw | U1, U6 | HARDWARE DEPENDENT |
| 19 | Multiple USB DACs | Yes | D (API) | inbox UAC2 or vendor driver; UAC2 limits (one clock source, explicit feedback only) [DOC] | high sample rates raise iso bandwidth | drift | hw (or fixed line out) + sw | U1 | DOCUMENTED CAPABILITY |
| 20 | Multiple USB sound cards | Yes | D (API) | inbox UAC1 | as 16 | drift | hw+sw | U1, U3 | DOCUMENTED CAPABILITY |
| 21 | Mixed USB interfaces (UAC1 + UAC2 + vendor drivers + wireless dongles) | Yes | P | per-device driver, no per-device pipeline | per-device formats | drift + differing latency | hw+sw | U1, U4 | THEORETICALLY FEASIBLE |
| 22 | 1 BT + 1 AUX | Yes | D (single A2DP stream is documented; separate endpoint for jack) | jack + BT radio | none notable | BT latency >> wired: delay wired output | sw (+hw) | E1 baseline | DOCUMENTED CAPABILITY |
| 23 | 2 BT + 2 AUX | Yes | P (BT part U) | 2nd AUX needs USB card on 1-jack laptop | BT airtime for 2 [INF] | BT vs wired alignment | sw | E1, V2 | THEORETICALLY FEASIBLE |
| 24 | 3 BT + 2 USB | Yes | P (BT part U) | 2 USB devices | 3 BT airtime [INF] | as above | sw | E2, U1 | THEORETICALLY FEASIBLE |
| 25 | 4 BT + 1 AUX | Yes | U (4-BT airtime) | as row 3 | as row 3 | as row 3 | sw | E2 | HARDWARE DEPENDENT |
| 26 | 5 BT + multiple USB/AUX | Yes | U | as row 4; USB BT dongles as mitigation | BT at capacity edge | as row 4 | sw | E2, E6 | HARDWARE DEPENDENT |
| 27 | BT + built-in speakers + HDMI/DP | Yes: separate adapters | D (API); laptop may auto-mute speakers when headphones inserted [HYP] | HDMI sink attached; display audio driver | HDMI sink delay unknown to Windows [UNVERIFIED] | HDMI/lipsync offsets, BT latency | hw+sw | V1, V3 | DOCUMENTED CAPABILITY |
| 28 | BT + USB DAC + monitor speakers (HDMI/DP monitor speakers, or powered monitors on the DAC's outputs) | Yes if monitor speakers are an HDMI endpoint or separate analog output; if fed from the DAC's one output they **share the DAC endpoint** | D (API) | DAC; monitor | as 19, 27 | three latency classes | hw+sw | V1, U1 | DOCUMENTED CAPABILITY |
| 29 | 5-10 mixed endpoints | Yes | P; no documented count limit; BT fraction limited | USB controller capacity, CPU, BT airtime | aggregate resampling CPU; USB iso | N threads, N drifts | sw | MX-P1..P3 | HARDWARE DEPENDENT |
| 30 | Arbitrary N | Yes while endpoints exist | UNKNOWN (no documented cap; practical caps unmeasured) | none | measure | measure | sw | MX-P1..P3 | UNKNOWN |

(Row counts: DOCUMENTED CAPABILITY = rows 16, 17, 19, 20, 22, 27, 28 -> 7. THEORETICALLY FEASIBLE = 1, 2, 6, 7, 21, 23, 24 -> 7. HARDWARE DEPENDENT = 3, 4, 13, 14, 15, 18, 25, 26, 29 -> 9. REQUIRES ADDITIONAL HARDWARE = 9, 10, 12 -> 3. NOT INDEPENDENTLY ADDRESSABLE = 11 -> 1. UNSUPPORTED = 5b -> 1. UNKNOWN = 5a, 8, 30 -> 3. Total 31.)

## 4. Notes by row group

**Why "DOCUMENTED CAPABILITY" rows are not "verified".** Documentation establishes: (a) every endpoint is separately activated through the Core Audio API and mixed by the audio engine per endpoint; (b) endpoint state changes with jack/PnP presence; (c) the USB stack arbitrates isochronous bandwidth. It does not promise glitch-free simultaneous playback to a particular hardware mix, with measured sync. Sources: WINDOWS-AUDIO.md section 7.

**Bluetooth rows (1-8).** 
- Endpoint independence: Windows 11 creates one output endpoint per paired device (unified A2DP/HFP) [DOC: https://learn.microsoft.com/windows-hardware/drivers/bluetooth/bluetooth-classic-audio]. 
- Concurrency is the unknown: only a community-quoted Windows 10 1607 support statement ("BT stack only allow one BT connection one time", https://learn.microsoft.com/en-us/answers/questions/2352557/bluetooth-a2dp-multi-streaming , 2021) opposes it. 
- Single radio [DOC https://learn.microsoft.com/en-us/windows-hardware/drivers/bluetooth/bluetooth-faq]; 7-slave piconet [secondary: Wikipedia]. 
- Windows 11 Shared audio (LE Audio broadcast to 2 accessories) disables all other Bluetooth endpoints while active [DOC https://techcommunity.microsoft.com/blog/windowsosplatform/share-the-moment-listen-together-with-shared-audio/4522401]; this applies to LE Audio hardware only and is not a path for Classic headphones.
- HFP: mic or Communications stream on any BT target flips it to HFP mono 8/16 kHz [DOC]; Sonicast must never trigger it; other apps can.
- Independent volume: Sonicast software gain per output works regardless; endpoint/hardware volume via AVRCP absolute volume depends on headphone support [UNVERIFIED].
- Intel SST offload effect on rows 1-4: UNKNOWN (BLUETOOTH-SCALABILITY.md 3.4).
- Mitigation for rows 4/26/5b: USB UAC Bluetooth transmitter dongles (one endpoint each) bypass the single-radio rule; capacity untested.

**AUX rows (9-15).** Splitter row 11 yields one endpoint by construction; analog independent outputs require separate endpoints (cards/DACs/interfaces) except where a driver exposes separate host pins (row 13) or a multichannel device is partitioned by Sonicast (row 14). Reference laptop: one combo jack -> rows 9, 10, 12 require extra hardware. Shared-mode limit of 8 channels (inbox UAC2) bounds row 14 at 4 stereo pairs.

**USB rows (16-21).** Inbox UAC1/UAC2 drivers (https://learn.microsoft.com/windows-hardware/drivers/audio/usb-2-0-audio-drivers) create endpoints with no vendor driver; iso bandwidth is first-come-first-served (https://learn.microsoft.com/en-us/windows-hardware/drivers/usbcon/usb-bandwidth-allocation). Practical device count limits are UNKNOWN (row 18 marked HARDWARE DEPENDENT for that reason only).

**Heterogeneous rows (22-30).** Different transports run independent driver stacks and clocks [HYP], so rows without Bluetooth multiples are as good as their weakest component. Latency spread across transports (wired ~ms, USB ~ms, HDMI unknown, BT 100+ ms class [UNVERIFIED]) is handled by SYNCHRONIZATION.md, not by transport-specific pipelines. Row 27: speakers/headphones muting on jack insertion may remove the "speakers + headphone jack" pair from concurrency [HYP].

## 5. Recommendation and confidence
- Ship UI/engine semantics that show per-output capability **dynamically** (open succeeded / glitch counters) instead of static per-category promises. 
- Marketing/README statements should say "N endpoints" and cite verified numbers only after experiments; Bluetooth: "2 verified" at best until E1/E2 complete. 
- Confidence: **high** for the independence semantics in rows 11, 16-22, 27-28 at API level; **medium** for rows 9-15; **low** for rows 1-8, 25-26 (undocumented Windows behaviour); **low** for rows 29-30.

## 6. Open questions / required hardware experiments
Bluetooth: E1 2-sink A2DP; E2 3-5 sinks; E3 Intel SST offload on/off; E5 mic-open HFP switch while another sink streams; E6 USB BT transmitter dongles (1, 2, 3); E7 LE Audio / Shared audio eligibility; E8 measured latencies (SEE BLUETOOTH-SCALABILITY.md).
USB: U1 N USB audio devices incl. hub; U3 identical devices endpoint ID stability; U4 mixed driver classes and dongles; U6 xHCI controller limits.
AUX: V1 HDMI/DP endpoint states; V2 two or three USB sound cards (UAC1/2); V3 speaker+headphone concurrency on the laptop; A1 splitter electrical behaviour; A3 multichannel interface endpoint structure; A4 desktop Realtek front/rear.
Scale (matrix-local IDs; see PERFORMANCE-AND-SCALABILITY.md for that file's own P-series): MX-P1 CPU/memory with N outputs; MX-P2 drift over time; MX-P3 maximum concurrent render clients.

## 7. Sources (accessed 2026-12-12)
All claims in this matrix are sourced in the detailed files; primary sources:
- Bluetooth Classic Audio — https://learn.microsoft.com/windows-hardware/drivers/bluetooth/bluetooth-classic-audio (2025-07-18)
- Bluetooth FAQ — https://learn.microsoft.com/en-us/windows-hardware/drivers/bluetooth/bluetooth-faq (2024-09-06)
- Bluetooth LE Audio — https://learn.microsoft.com/en-us/windows-hardware/drivers/bluetooth/bluetooth-low-energy-audio (2025-08-27)
- Shared Audio blog — https://techcommunity.microsoft.com/blog/windowsosplatform/share-the-moment-listen-together-with-shared-audio/4522401 (announced 2026-05-26)
- Microsoft Q&A bluetooth a2dp multi streaming (community) — https://learn.microsoft.com/en-us/answers/questions/2352557/bluetooth-a2dp-multi-streaming
- Audio Endpoint Builder Algorithm — https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/audio-endpoint-builder-algorithm (2025-07-18)
- Audio Endpoint Devices — https://learn.microsoft.com/en-us/windows/win32/coreaudio/audio-endpoint-devices (2025-04-15)
- USB Audio 2.0 Drivers — https://learn.microsoft.com/windows-hardware/drivers/audio/usb-2-0-audio-drivers (2025-10-29)
- USB Bandwidth Allocation — https://learn.microsoft.com/en-us/windows-hardware/drivers/usbcon/usb-bandwidth-allocation (2025-07-18)
- Wikipedia Bluetooth (piconet 7 slaves, secondary) — https://en.wikipedia.org/wiki/Bluetooth
