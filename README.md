# Sonicast

> **One stream. Multiple devices.**

Sonicast routes desktop audio to multiple independent outputs at the same time. The
current Windows console prototype supports compatible Bluetooth, wired AUX/USB,
built-in, and external audio endpoints.

The goal is a lightweight, reliable, low-latency audio routing and synchronization engine
with a premium, minimal desktop experience. It runs fully locally: no accounts, no cloud,
no telemetry, no kernel drivers (user-mode first).

## Status

Phase 04 adds opt-in synchronization: drift correction, automatic and calibrated alignment, low-latency and video modes, per-application capture, and a latency breakdown with evidence labels. It is validated in software; acoustic synchronization on real devices has not been measured yet. Windows is the supported audio platform. PipeWire on Linux and Core Audio on macOS are planned. [Phase 04 report](docs/phases/PHASE-04.md)

## Build and run (prototype)

The Windows CLI uses the .NET 10 SDK (`global.json` pins 10.0.405). The process-loopback source requires Windows build 20348 or later.

```powershell
dotnet restore Sonicast.slnx
dotnet build Sonicast.slnx -c Release --no-restore -warnaserror
dotnet test --solution Sonicast.slnx -c Release --no-build --filter-not-trait "Category=Hardware"

dotnet run --project src/Sonicast.Cli -c Release -- help
dotnet run --project src/Sonicast.Cli -c Release -- list
dotnet run --project src/Sonicast.Cli -c Release -- inspect 1
dotnet run --project src/Sonicast.Cli -c Release -- diagnose            # non-audible
```

**Mirror Mode** leaves application playback on its native output and copies eligible audio to selected endpoints. Use `--source process` to capture eligible system audio while excluding Sonicast's own process tree, or `--source endpoint:<e>` to capture one endpoint. Endpoint loopback always rejects its own source as a target. Process loopback rejects the native Console and Multimedia defaults as targets unless you explicitly accept doubled playback with `--allow-native`. The `tone` source generates a test signal. Select endpoints by list index, exact ID, or short-ID prefix.

Add `--sync` to align managed outputs (`--mode synchronized|low-latency|video`), `--profile <name>` to apply a stored calibration, and `--source app:<pid|name>` to capture one application. Native playback in Mirror Mode cannot be delayed; for full alignment send the audio to an endpoint you do not listen to and capture that one ([calibration guide](docs/CALIBRATION.md), [Managed Mode](docs/research/MANAGED-MODE.md)). A removed device's pipeline stops until restart. Multichannel capture is reduced to front left/right for stereo targets. For audible checks, follow the prerequisites and commands in the [hardware regression checklist](docs/TESTING.md#phase-02b-physical-regression).

## Stack

C# and .NET 10 LTS, with a `net10.0` Core and a `net10.0-windows` WASAPI backend using NAudio. Tests use xUnit v3. GitHub Actions is configured to build and test the Core on Windows, Linux, and macOS and check the Windows backend and CLI on Windows. Avalonia with MVVM and self-contained platform-specific distribution are planned. [CI workflow](.github/workflows/ci.yml)

## What "multiple devices" means
Sonicast targets any number of **independently accessible Windows audio render endpoints** (Bluetooth, USB, analog jacks exposed as separate endpoints, HDMI/DisplayPort, built-in speakers). Headphones on a passive splitter share one endpoint. Multiple simultaneous Bluetooth headphones depend on Windows, the Bluetooth radio and drivers, and are **not yet verified** — see the [compatibility matrix](docs/research/MULTI-DEVICE-COMPATIBILITY.md).

## Repository layout

| Path | Purpose |
|---|---|
| `src/Sonicast.Core/` | Portable audio contracts, routing, buffering, rendering pipelines, and diagnostics |
| `src/Sonicast.Audio.Windows/` | Windows endpoint discovery, capture, render, and diagnostics |
| `src/Sonicast.Cli/` | Windows console host and backend composition |
| `tests/Sonicast.Core.Tests/` | Portable unit and simulated integration tests |
| `tests/Sonicast.Audio.Windows.Tests/` | Windows backend and CLI tests, including local non-audible device tests |
| `docs/` | Architecture, roadmap, decisions, progress, testing strategy, research |
| `docs/phases/` | Per-phase plans and completion reports |
| `docs/research/` | Research findings with sources |

## Documentation

- [Architecture](docs/ARCHITECTURE.md)
- [Roadmap](docs/ROADMAP.md)
- [Progress](docs/PROGRESS.md)
- [Decisions](docs/DECISIONS.md)
- [Testing](docs/TESTING.md)
- [Calibration](docs/CALIBRATION.md)

## License

The project license is an open decision for Phase 11. [Decision log](docs/DECISIONS.md#d-025--open--licensing)
