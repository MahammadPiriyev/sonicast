# LIBRARY-EVALUATION: .NET SDK/TFM, NAudio vs COM interop, UI, tests, licenses

> Phase 01 research, Workstream B. Design only: no SDK was installed, no package restored, no project created. Labels: **[C]** documented/verified from an official or registry source, **[V]** verified live on 2026-12-12 (NuGet API, GitHub source), **[P]** proposal, **[H]** engineering hypothesis (not verified in this session), **[UNKNOWN]** needs an experiment.
> Local facts collected and re-checked: `dotnet --list-sdks` = 9.0.200 and 11.0.100 only; runtimes include `Microsoft.NETCore.App` 10.0.15 and 11.0.0 and `Microsoft.WindowsDesktop.App` runtimes [V, local]. Windows 11 build 26300.

## 1. Scope

(a) .NET SDK/TFM/global.json decision (open decision O-001); (b) NAudio and alternatives (O-003); (c) UI framework (O-007); (d) test framework; (e) dependency license risks (feeds O-008). Audio behaviour lives in the other research files.

## 2. Key findings

1. **SDK 11.0.100 officially can build `net10.0-windows` (WPF)**: "A given SDK supports a fixed set of frameworks, capped to the target framework of the runtime it ships with" (the .NET 8 SDK example supports net7/6/5 but not net9) [C, S1]. So SDK 11 supports net10.0 and net11.0 and below. It has not been proven by a build in this session (E-LIB-1).
2. **Installing the .NET 10 SDK is preferable**: .NET 10 is LTS, released 2025-11-11, supported to 2028-11-14 [C, S2]; the latest 10.x SDK is 10.0.405 (2026-12-08) [V, S3]. SDK 9.0.200 is end of life (.NET 9 EOL 2026-11-10) and must not be used for anything [C, S2/S3]. It aligns the SDK with the TFM, makes `global.json` pin natural, and matches CI.
3. **Exact manual command (verified on Learn, page updated 2026-12-04):** `winget install Microsoft.DotNet.SDK.10` (package IDs `Microsoft.DotNet.SDK.10` and `Microsoft.DotNet.SDK.11` both listed) [C, S4]. The installers are side-by-side capable [C, S4].
4. **TFM recommendation: `net10.0-windows`** (no OS version suffix) plus an `OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)` (or 20348) guard around process loopback. Process loopback is pure COM interop and needs no Windows SDK/WinRT TFM contract [C/H].
5. **NAudio verdict: adopt `NAudio.Core` + `NAudio.Wasapi` 3.3.0 behind Sonicast interfaces (hybrid)**; direct COM for the few missing pieces. 3.3.0 published 2026-10-19, MIT, actively maintained (last commit 2026-11-26), already contains process loopback [V, S5-S8]. Do not reference the `NAudio` meta-package (pulls Midi/WinMM/etc.).
6. **UI: WPF** (matches proposal). WinUI 3 and WinForms are viable but not better for this project [H].
7. **Tests: xUnit v3 (`xunit.v3` 4.0.4, 2026-12-04, Apache-2.0)**; v2 last released 2.9.3 on 2025-01-08 [V, S9].
8. **Licenses: all candidate dependencies are permissive (MIT/Apache-2.0)**; avoid bundling VB-CABLE; Windows App SDK carries Microsoft license terms (only relevant if WinUI 3 is chosen) [V/C].

## 3. Detailed findings

### 3.1 (a) .NET SDK, TFM, global.json

SDK selection and TFM compatibility [C]:
- "When you run an SDK command, the SDK uses the latest installed version", even if the project targets an earlier runtime; pin with `global.json` [S1].
- TFMs: `net10.0-windows` exists and is "Subsequent version of `net9.0-windows`"; WinForms/WPF projects "should target `netX.0-windows`" [S10]. `net11.0-windows` translates to `TargetPlatformMoniker = Windows,Version=7.0` [S10], i.e. no OS version in the TFM means platform version 7.0.
- Optional OS version in the TFM selects reference assemblies/NuGet assets and "doesn't control the OS version that your app supports at runtime" [S10].
- Local targeting packs for 10.0.15 (`Microsoft.NETCore.App.Ref`, `Microsoft.WindowsDesktop.App.Ref`) are installed (verified locally), so an offline restore of a `net10.0-windows` WPF project from SDK 11 should work [H]. A TFM with an OS version (`net10.0-windows10.0.19041.0`) would additionally need the Windows SDK projection pack (`Microsoft.Windows.SDK.NET.Ref`), which is not in the local list and would be downloaded from NuGet [H].
- Language version defaults to the one tied to the TFM (C# 14 for net10.0) so SDK 11 does not silently raise it [H].
- `CheckSdkVulnerabilities=true` makes the build warn when the resolved SDK is vulnerable (NETSDK1238), end of life (NETSDK1239) or on a stale feature band (NETSDK1240) [C, S1] - recommended in `Directory.Build.props`.

Why install .NET 10 SDK anyway [P]: LTS parity between SDK/runtime/TFM; official guidance for apps is to target and test on the same major; SDK 11 is STS (EOS 2028-11-14 is listed for both, but .NET 10 is the LTS) [C, S2]; fewer surprises with analyzers; CI (GitHub Actions `actions/setup-dotnet` with `global-json-file`) mirrors local. Downside: one more installer (admin).

Manual command for the user (do not run automatically) [C, S4]:
```powershell
winget install Microsoft.DotNet.SDK.10
```
Alternative without admin or winget (script from Microsoft; installs to user profile) [C, S4]:
```powershell
Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile $env:TEMP\dotnet-install.ps1
& $env:TEMP\dotnet-install.ps1 -Channel 10.0
```
(`-Channel 10.0` selects the SDK of the 10.0 channel; the script's default is the latest LTS, which is .NET 10 per Learn [S4].)

`global.json` options (both use `rollForward: latestFeature`; semantics from the Learn table: highest *installed* feature band and patch matching the requested major.minor, >= requested) [C, S11]:

Option A, works today with only SDK 9.0.200 + 11.0.100 installed (SDK 11 builds net10.0):
```json
{
  "sdk": {
    "version": "11.0.100",
    "rollForward": "latestFeature",
    "allowPrerelease": false
  }
}
```
Result: SDK 11.0.x (e.g. 11.0.101 once installed); never SDK 9; never 12.x.

Option B, recommended after installing the .NET 10 SDK (reproducible LTS toolchain):
```json
{
  "sdk": {
    "version": "10.0.100",
    "rollForward": "latestFeature",
    "allowPrerelease": false
  }
}
```
Result: highest installed 10.0.x SDK (10.0.405 at the time of writing [V, S3]); SDK 11 is ignored even though installed. **Sequencing warning:** committing Option B before the .NET 10 SDK is installed makes every `dotnet` command in the repo fail with "compatible SDK not found" [C, S11 matching rules]. Stricter variant for CI locking: `"version": "10.0.405", "rollForward": "disable"` (exact; manual bumps). The `version` field requires a full version (no wildcards or ranges) [C, S11].
With SDK 10+, `global.json` can also set `"test": { "runner": "Microsoft.Testing.Platform" }` for xUnit v3 [C, S11].

Self-contained vs framework-dependent [P/H]:
| Mode | Pros | Cons | Use |
|---|---|---|---|
| Framework-dependent | small, patched by Microsoft Update (installer SxS) [C, S4] | user must install .NET 10 Desktop Runtime (`winget install Microsoft.DotNet.DesktopRuntime.10` [C, S4]) | development, tests, CI |
| Self-contained (win-x64) | no prerequisite, pinned runtime | larger download, we service runtime fixes; WPF trimming and NativeAOT are not supported [H] so no size win | release builds (decide in Phase 09) |
`RollForward` for framework-dependent apps defaults to `Minor`; keep default (runtime 10.0.x only) [C, S12].

TFM and process loopback [C/H]: `ActivateAudioInterfaceAsync` with `AUDIOCLIENT_ACTIVATION_PARAMS` is a COM call (mmdevapi); no WinRT contract. NAudio 3.0.1 notes that plain `netX.0-windows` projects "may now get CA1416 warnings for process-loopback capture" and need a build-19041 guard (S6). Options: (1) runtime guard `OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)` (analyzer-recognised) - **recommended**; (2) TFM `net10.0-windows10.0.19041.0`, needs the WinRT projection pack and brings WinRT types we do not use; (3) setting `SupportedOSPlatformVersion` above the TFM platform version is, to my knowledge, rejected by the SDK (NETSDK1135) [H, not verified]. Switch to option 2 only if a WinRT API (e.g. toast notifications) is adopted later.

Support lifecycle [C, S2]: .NET 10 LTS, released 2025-11-11, end of support 2028-11-14. .NET 9 STS EOL 2026-11-10. .NET 11 STS released 2026-11-10, end of support 2028-11-14. Release index (live) shows 10.0 latest 10.0.16 / SDK 10.0.405 (2026-12-08) and 11.0 latest 11.0.1 / SDK 11.0.101 [V, S3].

### 3.2 (b) NAudio

Facts [V unless noted]:
- Latest stable on nuget.org: **NAudio 3.3.0, published 2026-10-19T21:25Z**, `licenseExpression` MIT; prerelease 3.4.0-preview.1 (2026-10-24) and **3.4.0-preview.2 (2026-11-26)** [S5]. Package `NAudio.Wasapi` 3.3.0 ships only `lib/net9.0/NAudio.Wasapi.dll` (+XML docs); `NAudio` meta-package 3.3.0 depends on `NAudio.Core`, `NAudio.Midi`, `NAudio.Wasapi`, `NAudio.WinMM` (net9.0) [S5, nupkg listing].
- A net9.0 asset is consumable from net10.0-windows (higher TFM compatible) [C by TFM rules, S10].
- Maintenance: GitHub repo `naudio/NAudio`, maintained by Mark Heath, 6.3k stars, last commits 2026-11-24/26 (bug fixes, docs); release cadence 3.0.0 (2026-08-15), 3.0.1 (08-18), 3.1.0 (09-07), 3.2.0 (10-15), 3.3.0 (10-19) [S6, S7]. Rapid 3.x churn is both a sign of life and an API-stability risk.
- 3.0 modernisation: new `WasapiPlayer`/`WasapiRecorder` with builders, `WasapiOut` marked obsolete (its exclusive-mode resampler removed), "zero-copy buffers", MMCSS option, IAudioClient3 low-latency option, per-process loopback, Native-AOT-compatible COM via source generation [S6, S8 source]. `WasapiRecorderBuilder.WithProcessLoopback(pid, ProcessLoopbackMode.{Include|Exclude}TargetProcessTree)` + `BuildAsync()` (PR #1348 merged 2026-06-25; documents Windows 10 2004 minimum; 44.1 kHz stereo float default; cannot be combined with low-latency) [S13, S8].
- Relevant classes: `MMDeviceEnumerator`, `MMDevice`, `MMDeviceNotificationClient` (events; synchronous mode must not call back into the audio stack) [S8], `AudioClient`, `AudioRenderClient` (`RenderBufferLease` is a `ref struct`: no allocation, direct `Span<byte>` over the endpoint buffer), `AudioSessionEventsCallback` + `AudioSessionDisconnectReason`, `AudioEndpointVolume`, `WasapiPlayer` (event-driven thread, MMCSS via `AvSetMmThreadCharacteristics`, `AutoConvertPcm | SrcDefaultQuality` in standard shared mode) [S8 source reading].
- Gaps found by inspection [V]: no `IAudioClockAdjustment`/RATEADJUST wrapper; no `PKEY_AudioEndpoint_StableId`/ContainerId/EnumeratorName convenience in the XML docs (property store may still allow arbitrary keys: UNKNOWN); `WasapiPlayer` is a pull model over `IWaveProvider` and stops when `Read` returns 0 bytes (provider must pad with silence for a live feed); wrapper methods throw on failure HRESULTs (exceptions on failure edges, not steady state); `playThread` is created with `IsBackground = true` and named; supervisor-style recovery is the caller's job.
- Threading/allocation: `WaitHandle.WaitAny` over a preallocated array (no steady-state allocation), zero-copy lease; per-call allocations inside user `IWaveProvider` are ours to avoid [source reading].

Comparison:
| Criterion | NAudio 3.x | Direct COM (CsWin32 or hand-written) | Hybrid (recommended) |
|---|---|---|---|
| Time to PoC | fastest | slowest | fast |
| Process loopback | built in (new, 2026) | write activation + completion handler (~100 lines incl. agile handler) | NAudio, with our own fallback |
| RATEADJUST, StableId, raw property keys | missing/UNKNOWN | trivial | direct COM for these |
| RT safety control | decent (zero-copy), exceptions on failures | full (`PreserveSig`, no exceptions) | NAudio hot path first; replace only if measured need |
| Dependencies | MIT, 2 packages | CsWin32 (MIT, 0.3.371, 2026-11-10 [V]) source generator, 0.x versioning | both |
| Risk | upstream API churn, young process-loopback code | our maintenance burden | contained by interfaces |
| AOT/trim | AOT-compatible claims [S6] | `[GeneratedComInterface]` OK | n/a (WPF) |

CsWin32 [C/H]: MIT; source generator producing P/Invoke and COM interop from Win32 metadata (`.winmd`); does not ship large assemblies; version is still 0.x (0.3.371), so generated shapes may change [S14]. Whether `IAudioClient3`, `IMMNotificationClient`, `AUDIOCLIENT_ACTIVATION_PARAMS` and `ActivateAudioInterfaceAsync` are all in the metadata: UNKNOWN (E-LIB-3). Hand-written `[GeneratedComInterface]` (.NET 8+) is the other route; NAudio 3 itself uses COM source generation (`[GeneratedComClass]` seen in its notification client docs) [S8].

CSCore [V]: last NuGet release 1.2.1.2 on 2017-10-22; no process loopback; unmaintained. Reject.

WinRT `AudioGraph` [C/H]: Microsoft recommends AudioGraph "wherever possible for new application development" for interactive/music creation, WASAPI when more control or lower latency is needed [S15]. For Sonicast it is not a meaningful alternative: no process-loopback/loopback capture of arbitrary system audio, no per-endpoint drift hooks, no packet-level health, and (hypothesis, UNVERIFIED) one device output node per graph. It would also force the WinRT TFM.

Windows Media Foundation resampler / `MediaFoundationResampler` in NAudio.Wasapi: exists (O-004 belongs to SYNCHRONIZATION and MULTI-DEVICE-RENDERING); not evaluated further here.

Verdict [P]: NAudio 3.3.0 (`NAudio.Core` + `NAudio.Wasapi` only), pinned to an exact version, all use behind `ICaptureSource`, `IRenderSink`, `IEndpointCatalog`; direct COM for RATEADJUST, property keys, and anything that fails an experiment. Re-evaluate at Phase 02 exit. **Confidence 75%.**

### 3.3 (c) UI framework (brief) [H unless noted]

| | WPF | WinUI 3 | WinForms |
|---|---|---|---|
| Ships with | .NET Desktop Runtime / self-contained; target `net10.0-windows` [C, S10] | Windows App SDK (2.7.2 published 2026-12-08 [V]) runtime/packaging decisions | .NET Desktop Runtime |
| Maturity | very mature, huge ecosystem; MVVM via CommunityToolkit.Mvvm 8.4.2 (MIT, 2026-03-25 [V]) | newer, more moving parts (packaged vs unpackaged, runtime redistribution) | very mature, dated look |
| Footprint | moderate | larger (WinAppSDK + XAML islands/runtime) | smallest |
| Tray icon | no first-party WPF control; use WinForms `NotifyIcon` via `UseWindowsForms` or a community package (H.NotifyIcon exists for WPF and WinUI; WinUI package observed at 2.4.1, .NET 10 support unverified [S16]) | no first-party tray API; community package only | built-in `NotifyIcon` |
| Fit for "premium minimal" | good with custom styles | good, but Fluent by default | weak |
Recommendation: WPF + CommunityToolkit.Mvvm; revisit only if Windows 11 Fluent materials become a hard requirement. (WPF's own Fluent theme support in recent .NET versions: UNVERIFIED.)

### 3.4 (d) Test framework

- `xunit.v3` **4.0.4** published 2026-12-04, Apache-2.0; supports ".NET Framework 4.7.2 or later, and .NET 8 or later"; depends on `xunit.v3.mtp-v2`; `xunit.runner.visualstudio` 4.0.2 (2026-12-04) [V, S9]. v3 test projects are standalone executables on the Microsoft Testing Platform (MTP package 2.5.3, MIT, 2026-11-11 [V]) [C, S17]. xUnit v2 (`xunit` 2.9.3) last released 2025-01-08 [V]: treat as legacy.
- `dotnet test` integrates with MTP natively from SDK 10 through `global.json` `test.runner` [C, S11].
- Hosted CI runners have no audio hardware: tests must target abstractions and fakes (consistent with `docs/TESTING.md`); hardware tests stay manual (`PENDING HARDWARE VERIFICATION`).

### 3.5 (e) License risks

| Dependency | License | Notes |
|---|---|---|
| .NET runtime/SDK, WPF | MIT (platform) [H] | |
| NAudio.Core/Wasapi 3.3.0 | MIT [V] | Copyright 2008-2026 Mark Heath (LICENSE text read) |
| CsWin32 (if used) | MIT [V] | build-time only |
| CommunityToolkit.Mvvm | MIT [V] | |
| xunit.v3, xunit.runner.visualstudio | Apache-2.0 [V] | test-only |
| Microsoft.Testing.Platform | MIT [V] | test-only |
| Windows App SDK (only if WinUI 3) | Microsoft license terms (NuGet license URL, not an SPDX expression) [V] | not OSS-standard; check redistribution before choosing |
| CSCore | custom license.md link [V]; unmaintained | reject |
| VB-CABLE (user-installed) | donationware; bundling/redistribution terms not reviewed | never bundle; document as optional user install [C, S18] |
| Windows SDK/driver samples (sysvad) | MS-PL-style sample license [H] | not used |
All chosen dependencies are compatible with an MIT or Apache-2.0 Sonicast (O-008) and with GPL-3.0 (MIT and Apache-2.0 are GPLv3-compatible) [H]. Run a license scan (e.g. `dotnet-project-licenses`/GitHub dependency review) in CI before release.

## 4. Risks and mitigations

| Risk | Mitigation |
|---|---|
| SDK 11 build of net10.0-windows WPF fails for an unforeseen reason | E-LIB-1 first thing in Phase 02; fallback: install SDK 10 |
| Global.json Option B committed before SDK 10 install | Sequence: install -> verify `dotnet --list-sdks` -> commit |
| NAudio 3.x API churn | Pin exact version, wrap behind interfaces, contract tests |
| NAudio process-loopback defects (young code) | Experiments E-CAP-*, fallback to endpoint loopback, hand-written activation as plan C |
| CA1416 warnings treated as errors | Guard with `OperatingSystem.IsWindowsVersionAtLeast`; do not blanket-suppress |
| WPF tray icon | Decide `NotifyIcon` vs community package in Phase 05; no dependency added now |
| NuGet network needs (first restore) | Restore once online; commit lock files if desired |

## 5. Recommendation and confidence

1. Install .NET 10 SDK (`winget install Microsoft.DotNet.SDK.10`), then use global.json Option B; until then Option A is acceptable. TFM `net10.0-windows`; framework-dependent for dev, self-contained for release (decide Phase 09). Confidence 85%.
2. NAudio.Wasapi/Core 3.3.0 hybrid. Confidence 75%.
3. WPF + CommunityToolkit.Mvvm (not yet added). Confidence 80%.
4. xunit.v3. Confidence 85%.
5. Record decisions in `docs/DECISIONS.md` only after maintainer approval (new NuGet dependencies require approval).

## 6. Open questions / experiments

| ID | Question | Method |
|---|---|---|
| E-LIB-1 | Does SDK 11.0.100 restore/build/run a trivial `net10.0-windows` WPF project offline? | Throwaway project outside the repo, `dotnet build` / `dotnet run`; expect success |
| E-LIB-2 | Does an SDK-11-built net10 app run on installed runtime 10.0.15 Desktop? | Same project |
| E-LIB-3 | Are `IAudioClient3`, `IAudioClockAdjustment`, `ActivateAudioInterfaceAsync`, `AUDIOCLIENT_ACTIVATION_PARAMS` in CsWin32 metadata? | Generate with `NativeMethods.txt` in a throwaway project |
| E-LIB-4 | Can NAudio read arbitrary `PROPERTYKEY`s (StableId, ContainerId, EnumeratorName) via `MMDevice.Properties`? | Inspect/test in PoC |
| E-LIB-5 | `NETSDK1135` behaviour for `SupportedOSPlatformVersion` > TFM platform version | Build experiment |
| E-LIB-6 | Is the NuGet `Microsoft.Windows.SDK.NET.Ref` needed/available offline for OS-versioned TFM? | Build experiment |

## 7. Sources

- S1 Microsoft Learn, "Select which .NET version to use" (2026-12-04). https://learn.microsoft.com/en-us/dotnet/core/versions/selection
- S2 .NET support policy. https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core (read 2026-12-12)
- S3 .NET release index JSON. https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json (queried 2026-12-12)
- S4 Microsoft Learn, "Install .NET on Windows" (2026-12-04). https://learn.microsoft.com/en-us/dotnet/core/install/windows
- S5 nuget.org NAudio / NAudio.Wasapi package pages and registration API (queried 2026-12-12). https://www.nuget.org/packages/NAudio , https://www.nuget.org/packages/NAudio.Wasapi
- S6 NAudio GitHub releases. https://github.com/naudio/NAudio/releases
- S7 NAudio repo and commits. https://github.com/naudio/NAudio
- S8 NAudio source: `WasapiPlayer.cs`, `AudioRenderClient.cs`, `MMDeviceNotificationClient.cs`, `WasapiRecorderBuilder.cs`, `LICENSE` (main branch, read 2026-12-12). https://github.com/naudio/NAudio/tree/main/src/NAudio.Wasapi
- S9 nuget.org registration API: xunit.v3 4.0.4, xunit 2.9.3, xunit.runner.visualstudio 4.0.2, nuspec for xunit.v3 (queried 2026-12-12). https://www.nuget.org/packages/xunit.v3
- S10 Microsoft Learn, "Target frameworks in SDK-style projects" (2026-11-16). https://learn.microsoft.com/en-us/dotnet/standard/frameworks
- S11 Microsoft Learn, "global.json overview" (2026-04-30). https://learn.microsoft.com/en-us/dotnet/core/tools/global-json
- S12 Microsoft Learn, "Select which .NET version to use" (roll-forward section) - same as S1.
- S13 NAudio PR #1348 and issue #878. https://github.com/naudio/NAudio/pull/1348 , https://github.com/naudio/NAudio/issues/878
- S14 microsoft/CsWin32 README; nuget.org Microsoft.Windows.CsWin32 0.3.371. https://github.com/microsoft/CsWin32
- S15 Microsoft Learn, "Low Latency Audio" (2025-03-26). https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/low-latency-audio
- S16 nuget.org H.NotifyIcon.WinUI (search result only; target frameworks not verified). https://www.nuget.org/packages/H.NotifyIcon.WinUI
- S17 xUnit.net v3 "What's new" (page dated 2025-08-14). https://xunit.net/docs/getting-started/v3/whats-new
- S18 VB-Audio, "VB-CABLE". https://vb-audio.com/Cable/
