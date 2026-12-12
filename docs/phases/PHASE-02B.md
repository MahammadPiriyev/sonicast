# Phase 02B — Cross-platform architecture

## Objective and dependencies

Split the portable engine from Windows audio integration while preserving the Phase 02 CLI and its verified audio path. This phase depends on the approved Phase 02 baseline at `1f349f8`, .NET SDK 10.0.405, and the existing NAudio 3.3.0 and xUnit v3 4.0.4 pins.

## Deliverables

- The original Core, CLI, and Core test projects now sit alongside `Sonicast.Audio.Windows` and `Sonicast.Audio.Windows.Tests`. Core and its test suite target `net10.0`. The backend, CLI, and Windows test suite target `net10.0-windows`. Core has no project or package references. The Windows host selects the backend, which depends on Core contracts.
- The Windows backend owns endpoint discovery, raw Windows metadata, notifications, loopback capture, WASAPI rendering and format probes, COM wrappers, and MMCSS. The render thread prepares the sink before its first write, and the sink releases thread-specific resources during stop even when prefill fails.
- Mirror Mode preserves native application playback. Windows process loopback excludes the Sonicast process tree and excludes native default outputs from targets unless the user explicitly allows duplication. Endpoint loopback rejects the captured endpoint at validation and engine startup. The engine also rejects endpoint-loopback capture before opening any sink when both the source and caller omit the captured endpoint ID.
- Shared audio algorithms and bounded buffers remain in Core. Endpoint IDs are opaque and must remain distinct under the engine's ordinal case-insensitive comparison. Future backends must define their own device capabilities and pass isolation checks before offering mirror or managed routing.
- [Architecture](../ARCHITECTURE.md), [decisions D-033–D-035](../DECISIONS.md), and the [roadmap](../ROADMAP.md) record the Windows-first scope, future PipeWire and Core Audio backends, Avalonia with MVVM, and the Managed Mode boundary. README, progress, testing instructions, and the [historical Phase 02 report](PHASE-02.md) reflect the maintainer's confirmed observations.

## Verification commands

Executed from the repository root on Windows x64:

```powershell
dotnet --version
dotnet restore Sonicast.slnx
dotnet build Sonicast.slnx -c Debug --no-restore -warnaserror
dotnet build Sonicast.slnx -c Release --no-restore -warnaserror
dotnet test --project tests/Sonicast.Core.Tests/Sonicast.Core.Tests.csproj -c Release --no-build --no-restore
dotnet test --project tests/Sonicast.Audio.Windows.Tests/Sonicast.Audio.Windows.Tests.csproj -c Release --no-build --no-restore --filter-not-trait 'Category=Hardware'
dotnet test --project tests/Sonicast.Audio.Windows.Tests/Sonicast.Audio.Windows.Tests.csproj -c Release --no-build --no-restore --filter-trait 'Category=Hardware'
$cli = 'src/Sonicast.Cli/bin/Release/net10.0-windows/sonicast.dll'
dotnet $cli help
dotnet $cli list --json
dotnet $cli inspect 1 --json
dotnet $cli diagnose --json
dotnet list src/Sonicast.Core/Sonicast.Core.csproj package --include-transitive --no-restore
dotnet list src/Sonicast.Core/Sonicast.Core.csproj reference
```

The pre-change Debug and Release builds passed with zero warnings. The full baseline command `dotnet test --solution Sonicast.slnx -c Release --no-build --no-restore` passed 238 cases with zero failed or skipped.

## Results and acceptance

| Check | Result |
|---|---|
| Restore and Debug/Release builds with SDK 10.0.405 | Five projects restored. Both builds passed with zero warnings and errors. |
| Portable Core suite on Windows | 199 passed, including the 64-endpoint simulation. |
| Deterministic Windows backend and CLI suite | 44 passed. |
| Device-dependent, non-audible Windows WASAPI suite | All seven passed. |
| Total | 250 passed, zero failed, zero skipped. |
| CLI smoke checks | Help, safe enumeration of two active endpoints, inspection of the first endpoint, and diagnosis without the optional capture probe passed. |
| Core dependency graph | No project references or direct/transitive NuGet packages for `net10.0`. |

The original 238 cases retain their coverage. The twelve additional cases cover assembly boundaries, captured-source identity and fail-closed disposal, scheduling preparation and stop after normal operation or prefill failure, Windows process-loopback capability limits, and creation of an unopened endpoint loopback with a reported source identity. Windows role and device-container cases moved to the Windows suite. The 50-cycle lifecycle check retains thread and disposal assertions on every platform. Handle/file-descriptor counts are checked on Windows and Linux because .NET does not populate the count on macOS.

Phase 02B is complete for the tested Windows configuration. The maintainer confirmed post-refactoring playback and capture. Phase 03 requires separate approval.

## CI and physical checks

The [CI workflow](../../.github/workflows/ci.yml) builds and runs Core tests on Windows, Ubuntu, and macOS. A Windows job builds the entire solution and runs the deterministic Windows tests. Hosted runners exclude the hardware trait. The workflow uses the repository SDK pin and read-only repository access. [GitHub Actions workflow syntax](https://docs.github.com/en/actions/reference/workflows-and-actions/workflow-syntax) · [Checkout v6](https://github.com/actions/checkout/tree/v6) · [Setup .NET v5](https://github.com/actions/setup-dotnet/tree/v5)

Hosted Windows, Ubuntu, and macOS results are available from the [workflow runs](https://github.com/MahammadPiriyev/sonicast/actions/workflows/ci.yml). The local verification in this report ran on Windows.

The maintainer confirmed that the refactored build played audio through Bluetooth and AUX simultaneously, captured system audio, and mirrored it without duplicate playback in the tested setup. Acoustic synchronization measurements and simultaneous playback to multiple Bluetooth devices remain **PENDING**. [Playback regression checklist](../TESTING.md#phase-02b-physical-regression)

The closeout reran all 250 Release tests with zero failures or skips. With the Sonicast session mutex held as a backstop against starting audio, the Windows CLI rejected a captured endpoint used as a target (R1, exit 2) and a native target without opt-in (R3, exit 2). With `--allow-native`, it printed the duplicate-playback warning before the mutex blocked start (R7, exit 5). The mutex also blocked `diagnose` (exit 5). Automated tests cover the process-tree exclusion guard, default-output mute and unmute, the capture start gate, and per-output failure isolation. No OS audio settings changed during the closeout checks.

## Independent review and open risks

Independent review found no critical or high-severity regression. It confirmed that explicit WASAPI packet release, COM ownership, capture-before-render, single-instance protection, per-output isolation, the bounded ring, and shutdown order carry forward. The review prompted the fail-closed captured-ID check and clarified the backend's obligation to report the complete native set. Re-review confirmed the identity and cleanup paths.

- Windows default-output revalidation runs on the control thread. A default change can precede that revalidation, including during startup. Failed native queries retain the current mute state.
- Scope of process-loopback capture on non-default endpoints and simultaneous playback to multiple Bluetooth headphones need dedicated hardware tests. Native output may be outside the controllable rendering graph.
- Audible Bluetooth/AUX offset has no acoustic measurement in this phase. Actual WASAPI thread allocation and real-device scaling are outside the simulated 64-endpoint result.
- Managed Mode requires explicit source isolation, platform permissions, route ownership, safe restoration, and crash recovery. No Linux/macOS audio backend, Managed Mode, UI, or synchronization correction was implemented.
