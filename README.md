# Sonicast

> **One stream. Multiple devices.**

Sonicast is an open-source Windows desktop application that streams system audio to
multiple audio output devices at the same time — Bluetooth headphones, wired AUX/USB
headphones, external and built-in speakers, or any other compatible Windows audio endpoint.

The goal is a lightweight, reliable, low-latency audio routing and synchronization engine
with a premium, minimal desktop experience. It runs fully locally: no accounts, no cloud,
no telemetry, no kernel drivers (user-mode first).

## Status

**Phase 00 — Initialization (complete, awaiting approval for Phase 01).**
No application code exists yet. See [docs/PROGRESS.md](docs/PROGRESS.md) and
[docs/ROADMAP.md](docs/ROADMAP.md).

## Proposed stack (to be validated in Phase 01)

C# / .NET 10 · Windows Core Audio (WASAPI) · NAudio · WPF + MVVM · xUnit · GitHub Actions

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
