# Architecture & Process Decision Log

Format: ID · date · status (`Accepted`, `Proposed`, `Superseded`) · context · decision · alternatives · justification.

---

## D-003 · 2026-12-12 · Accepted — Dedicated Git repository for the project
- **Context:** The parent user-profile directory (`%USERPROFILE%`) is itself a Git repository; `sonicast/` was an untracked folder inside it.
- **Decision:** `git init -b main` inside `sonicast/`. No remote created.
- **Justification:** Isolates project history, avoids accidental commits into the home-directory repository.

---

## Open decisions (to resolve in Phase 01 or later)
| ID | Question | Notes |
|---|---|---|
| O-001 | Target framework: .NET 10 (LTS) vs other | Installed SDKs: 9.0.200 and 11.0.100 — **no .NET 10 SDK**. SDK 11 can likely build `net10.0`; verify and decide whether to install the .NET 10 SDK or pin via `global.json`. |
| O-002 | Capture method: endpoint loopback vs process loopback | Process loopback (Windows 10 2004+) may allow excluding Sonicast itself and per-app capture. |
| O-003 | NAudio vs direct WASAPI interop (or hybrid) | Evaluate NAudio maintenance status, .NET 10 compatibility, real-time suitability. |
| O-004 | Resampler choice | NAudio WDL resampler vs custom polyphase vs Media Foundation resampler. |
| O-005 | Feedback-prevention strategy when the default device is also an output target | Possibly capture a non-target "source" endpoint or use process loopback. |
| O-006 | Bluetooth latency handling and HFP fallback | Research A2DP latency ranges and profile switching behaviour. |
| O-007 | UI framework: WPF vs WinUI 3 | WPF proposed for lightness and maturity. |
| O-008 | License | Decide by Phase 09 (MIT / Apache-2.0 / GPL-3.0); check dependency licenses. |
