# Sonicast

> **One stream. Multiple devices.**

Sonicast is an open-source Windows desktop application that streams system audio to
multiple audio output devices at the same time — Bluetooth headphones, wired AUX/USB
headphones, external and built-in speakers, or any other compatible Windows audio endpoint.

The goal is a lightweight, reliable, low-latency audio routing and synchronization engine
with a premium, minimal desktop experience. It runs fully locally: no accounts, no cloud,
no telemetry, no kernel drivers (user-mode first).

## Status

**Phase 01 — Research and Feasibility: complete (CONDITIONAL GO), awaiting approval for Phase 02.**
No application code exists yet. Summary: [docs/research/FEASIBILITY-REPORT.md](docs/research/FEASIBILITY-REPORT.md). See [docs/PROGRESS.md](docs/PROGRESS.md) and
[docs/ROADMAP.md](docs/ROADMAP.md).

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
