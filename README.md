# Sonicast

> **One stream. Multiple devices.**

Sonicast is an open-source Windows desktop application that streams system audio to
multiple audio output devices at the same time — Bluetooth headphones, wired AUX/USB
headphones, external and built-in speakers, or any other compatible Windows audio endpoint.

The goal is a lightweight, reliable, low-latency audio routing and synchronization engine
with a premium, minimal desktop experience. It runs fully locally: no accounts, no cloud,
no telemetry, no kernel drivers (user-mode first).

## Status

**Phase 02 — Proof of Concept: implementation complete, hardware validation pending.**
A console prototype renders one audio source to any number of selected Windows render endpoints, each through its own pipeline. Simultaneous playback on real devices has **not yet been confirmed** by a listening test. See [docs/phases/PHASE-02.md](docs/phases/PHASE-02.md) and [docs/PROGRESS.md](docs/PROGRESS.md).

## Build and run (prototype)

Requires Windows 10 build 20348+ / Windows 11 and the .NET 10 SDK (`global.json` pins 10.0.405).

```powershell
dotnet build Sonicast.slnx -c Release -warnaserror
dotnet test --solution Sonicast.slnx -c Release --filter-not-trait "Category=Hardware"

dotnet run --project src/Sonicast.Cli -c Release -- help
dotnet run --project src/Sonicast.Cli -c Release -- list
dotnet run --project src/Sonicast.Cli -c Release -- inspect 1
dotnet run --project src/Sonicast.Cli -c Release -- diagnose            # non-audible
# Audible: start at low volume.
dotnet run --project src/Sonicast.Cli -c Release -- start --source tone --targets 1 2 --duration 10
dotnet run --project src/Sonicast.Cli -c Release -- start --source process --targets 1 2
```

Source modes: `tone` (safe test tone), `process` (all system audio except Sonicast's own; the Windows default output is refused as a target unless `--allow-native`, because audio would play twice there), `endpoint:<e>` (loopback of one endpoint, which can never also be a target). Endpoints are selected by list index, exact ID or short-ID prefix. Known limitations: no synchronization or latency compensation yet (outputs can be audibly offset, especially Bluetooth); a removed device stops its own output until restart; multichannel sources are reduced to front left/right.

## Stack (Phase 01 decisions)

C# / .NET 10 LTS (`net10.0-windows`) · WASAPI (process loopback + shared-mode rendering) · NAudio.Core/NAudio.Wasapi · WPF + MVVM · xUnit v3 · GitHub Actions — user-mode, no drivers.

## What "multiple devices" means
Sonicast targets any number of **independently accessible Windows audio render endpoints** (Bluetooth, USB, analog jacks exposed as separate endpoints, HDMI/DisplayPort, built-in speakers). Headphones on a passive splitter share one endpoint. Multiple simultaneous Bluetooth headphones depend on Windows, the Bluetooth radio and drivers, and are **not yet verified** — see the [compatibility matrix](docs/research/MULTI-DEVICE-COMPATIBILITY.md).

## Repository layout

| Path | Purpose |
|---|---|
| `src/` | Application and library source (from Phase 02) |
| `tests/` | Automated tests (from Phase 02) |
| `docs/` | Architecture, roadmap, decisions, progress, testing strategy, research |
| `docs/phases/` | Per-phase plans and completion reports |
| `docs/research/` | Research findings with sources |

## Documentation

- [Architecture](docs/ARCHITECTURE.md)
- [Roadmap](docs/ROADMAP.md)
- [Progress](docs/PROGRESS.md)
- [Decisions](docs/DECISIONS.md)
- [Testing](docs/TESTING.md)

## License

Not yet decided — tracked as an open decision for Phase 09 (see [docs/DECISIONS.md](docs/DECISIONS.md)).
