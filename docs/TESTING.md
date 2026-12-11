# Sonicast Testing Strategy

## Principles
1. **Never claim a test passed without executing it.** Record the exact command and result.
2. **Separate automated from hardware verification.** Every report has two sections:
   - *Automated verification* — builds, unit/integration tests, analyzers (run locally or in CI).
   - *Hardware verification* — performed manually on physical devices; results are marked `PENDING` until confirmed.
3. **Measured vs estimated.** Latency/drift numbers are labelled `measured` (with method and tooling) or `estimated` (with rationale).

## Test levels
| Level | Scope | Tooling | Runs where |
|---|---|---|---|
| Unit | Ring buffers, resampler math, delay lines, routing rules, view models | xUnit | Local + CI |
| Integration | Core engine against fake/in-memory audio endpoints | xUnit | Local + CI |
| Device | Real WASAPI enumeration/capture/render on the dev machine | xUnit (trait `Category=Hardware`), excluded from CI | Local only |
| Manual hardware | Audible sync, BT reconnect, hot-plug, sleep/resume | Checklist in `docs/phases/` | Manual |
| Soak | Long-running stability, CPU/memory | dotnet-counters, PerfView, custom stats | Local |

## Standard verification commands (valid once projects exist, Phase 02+)
```powershell
dotnet --list-sdks
dotnet build Sonicast.slnx -c Release -warnaserror
dotnet test Sonicast.slnx -c Release --filter "Category!=Hardware"
dotnet test Sonicast.slnx -c Release --filter "Category=Hardware"   # local, real devices
```

## Hardware test matrix (to be filled per phase)
| Scenario | Devices | Expected | Result | Verified by |
|---|---|---|---|---|
| Two wired outputs simultaneously | — | Both audible, no glitches | — | — |
| Wired + Bluetooth A2DP | — | Both audible, offset measured | — | — |
| Unplug one output during playback | — | Others continue uninterrupted | — | — |
| BT disconnect/reconnect | — | Output resumes automatically | — | — |
| Default device change | — | No feedback, capture continues | — | — |
| Sleep / resume | — | Pipelines recover | — | — |

## Resource & quality metrics (Phase 07)
CPU %, working set, handle count, GC count, buffer underruns/overruns per output, inter-device offset (ms), drift (ppm).
