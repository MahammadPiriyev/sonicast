# Building Sonicast

Requirements: Windows 11 and the .NET SDK pinned in [`global.json`](../global.json). PowerShell 7 is needed for the packaging scripts.

## Build and test

```powershell
dotnet restore Sonicast.slnx
dotnet build Sonicast.slnx -c Release --no-restore -warnaserror
dotnet test --solution Sonicast.slnx -c Release --no-build --filter-not-trait "Category=Hardware"
dotnet run --project src/Sonicast.Desktop -c Release
```

Tests with `Category=Hardware` use real audio devices and are run deliberately. See [Testing](TESTING.md).

## Command-line tool

`Sonicast.Cli` exposes the engine for diagnostics:

```powershell
dotnet run --project src/Sonicast.Cli -c Release -- help
dotnet run --project src/Sonicast.Cli -c Release -- list
dotnet run --project src/Sonicast.Cli -c Release -- diagnose   # silent
```

See the [calibration guide](CALIBRATION.md) and the [hardware regression checklist](TESTING.md#phase-02b-physical-regression) before audible checks.

## Release files

```powershell
$compiler = ./packaging/windows/Get-InnoSetup.ps1 -Destination artifacts/tools/innosetup
./packaging/windows/Build-Release.ps1 -InnoCompiler $compiler
```

The output in `artifacts/dist` is the installer, the portable ZIP and `SHA256SUMS.txt`. The version comes from `Version` in [`Directory.Build.props`](../Directory.Build.props).

`packaging/windows/Test-Installer.ps1` installs and uninstalls Sonicast. Run it only on a disposable machine; CI runs it on a fresh Windows runner.

`packaging/branding/New-BrandAssets.ps1` regenerates the application icon and installer images.

## Releasing

1. Set the version in `Directory.Build.props` and write `docs/releases/<version>.md`.
2. Push a `release/<version>` branch. The [release workflow](../.github/workflows/release.yml) builds, tests, packages and exercises the installer without publishing.
3. After review, push the tag `v<version>`. The workflow creates a **draft** release with the files attached; a version with a suffix is marked as a pre-release.
4. Check the draft and publish it by hand.
