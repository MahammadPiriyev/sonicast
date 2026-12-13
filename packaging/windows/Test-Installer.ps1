#Requires -Version 7
<#
.SYNOPSIS
    Installs, launches, upgrades and uninstalls Sonicast and verifies the result. Run only on a disposable machine.
.DESCRIPTION
    Expects the output of Build-Release.ps1 -UpgradeBaseline. It changes the current user's profile, so it refuses to
    run outside GitHub Actions without -AllowInstall, and it never runs where Sonicast is installed or has settings.
    No audio is played: the app is launched and closed, never started casting.
#>
param(
    [string]$Artifacts = (Join-Path $PSScriptRoot '..' '..' 'artifacts'),
    [switch]$AllowInstall
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not $AllowInstall -and $env:GITHUB_ACTIONS -ne 'true') {
    throw 'This script installs and uninstalls software. Use a disposable machine and pass -AllowInstall.'
}

$Artifacts = (Resolve-Path $Artifacts).Path
$dist = Join-Path $Artifacts 'dist'
$logs = New-Item -ItemType Directory -Force (Join-Path $Artifacts 'test' 'logs')
$setup = (Get-ChildItem $dist -Filter 'Sonicast-Setup-*-x64.exe' | Select-Object -First 1).FullName
$zip = (Get-ChildItem $dist -Filter 'Sonicast-*-portable.zip' | Select-Object -First 1).FullName
$baseline = Join-Path $Artifacts 'test' 'Sonicast-Setup-upgrade-baseline.exe'
$version = [regex]::Match((Split-Path $setup -Leaf), '^Sonicast-Setup-(.+)-x64\.exe$').Groups[1].Value

$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{6B348CAC-885E-4C81-B96B-565243810A73}_is1'
$defaultDir = Join-Path $env:LOCALAPPDATA 'Programs\Sonicast'
$customDir = Join-Path $env:LOCALAPPDATA 'SonicastTest Location'
$dataDir = Join-Path $env:LOCALAPPDATA 'Sonicast'
$startShortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Sonicast.lnk'
$desktopShortcut = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Sonicast.lnk'
if ((Test-Path $uninstallKey) -or (Test-Path $dataDir)) {
    throw 'Sonicast is already installed or has settings here. Refusing to touch them.'
}

$failures = [Collections.Generic.List[string]]::new()
function Test-That([string]$Name, [bool]$Condition) {
    if ($Condition) { Write-Host "PASS  $Name" }
    else { Write-Host "FAIL  $Name"; $failures.Add($Name) }
}

function Invoke-Setup([string]$Path, [string]$Log, [string[]]$Extra = @()) {
    $arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$(Join-Path $logs $Log)`"") + $Extra
    $process = Start-Process $Path -ArgumentList $arguments -PassThru
    if (-not $process.WaitForExit(180000)) { $process.Kill($true); throw "$Log did not finish." }
    return $process.ExitCode
}

# The first uninstaller process hands over to a temporary copy, so wait for its effects.
function Invoke-Uninstall([string]$Directory, [string]$Log) {
    $code = Invoke-Setup (Join-Path $Directory 'unins000.exe') $Log
    for ($i = 0; $i -lt 120 -and ((Test-Path $Directory) -or (Test-Path $uninstallKey)); $i++) {
        Start-Sleep -Milliseconds 500
    }
    return $code
}

function Start-App([string]$Directory) {
    $process = Start-Process (Join-Path $Directory 'Sonicast.exe') -PassThru
    for ($i = 0; $i -lt 240 -and -not $process.HasExited -and $process.MainWindowHandle -eq 0; $i++) {
        Start-Sleep -Milliseconds 250
        $process.Refresh()
    }
    Start-Sleep -Seconds 5
    $process.Refresh()
    return $process
}

# Closing the window quits the app because "keep in the tray" is off by default.
function Stop-App([Diagnostics.Process]$Process, [string]$Label) {
    $Process.Refresh()
    [void]$Process.CloseMainWindow()
    $closed = $Process.WaitForExit(20000)
    Test-That "$Label closes when its window is closed" $closed
    if (-not $closed) { $Process.Kill($true) }
    else { Test-That "$Label exits with code 0" ($Process.ExitCode -eq 0) }
    Test-That "$Label leaves no process behind" (-not (Get-Process Sonicast -ErrorAction SilentlyContinue))
}

function Get-Registration([string]$Name) { (Get-ItemProperty $uninstallKey).$Name }
function Get-DataHashes {
    Get-ChildItem $dataDir -Recurse -File | Sort-Object FullName | ForEach-Object { "$($_.Name) $((Get-FileHash $_.FullName).Hash)" }
}

Write-Host "Testing Sonicast $version on $((Get-CimInstance Win32_OperatingSystem).Caption)"

# Artifact integrity
foreach ($line in Get-Content (Join-Path $dist 'SHA256SUMS.txt')) {
    $hash, $name = $line -split '\s+', 2
    Test-That "checksum matches $name" ((Get-FileHash (Join-Path $dist $name)).Hash -eq $hash)
}
$unpacked = Join-Path $Artifacts 'test' 'portable'
[IO.Compression.ZipFile]::ExtractToDirectory($zip, $unpacked)
$portable = Join-Path $unpacked 'Sonicast'
foreach ($file in 'Sonicast.exe', 'coreclr.dll', 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'README.txt', 'licenses') {
    Test-That "portable ZIP contains $file" (Test-Path (Join-Path $portable $file))
}
$runtime = Get-Content (Join-Path $portable 'Sonicast.runtimeconfig.json') -Raw
Test-That 'application is self-contained' ($runtime -match '"includedFrameworks"')
Test-That 'no debug symbols are shipped' (-not (Get-ChildItem $portable -Recurse -Filter *.pdb))
Test-That 'executable reports the product version' ((Get-Item (Join-Path $portable 'Sonicast.exe')).VersionInfo.ProductVersion -eq $version)

# Clean installation with default options
Test-That 'clean install succeeds' ((Invoke-Setup $setup 'clean-install.log') -eq 0)
Test-That 'files are in the per-user default folder' (Test-Path (Join-Path $defaultDir 'Sonicast.exe'))
Test-That 'Start Menu shortcut exists' (Test-Path $startShortcut)
Test-That 'Desktop shortcut is off by default' (-not (Test-Path $desktopShortcut))
Test-That 'Windows Settings lists the version' ((Get-Registration 'DisplayVersion') -eq $version)

$app = Start-App $defaultDir
Test-That 'installed app opens its window' (-not $app.HasExited -and $app.MainWindowHandle -ne 0)
if (-not $app.HasExited) {
    $runtimePath = ($app.Modules | Where-Object ModuleName -eq 'coreclr.dll').FileName
    Test-That 'installed app uses its own .NET runtime' ($runtimePath -like "$defaultDir*")
    Test-That 'setup refuses to run while the app is open' ((Invoke-Setup $setup 'while-running.log') -ne 0)
    Test-That 'the running app survives the refused setup' (-not $app.HasExited)
    Stop-App $app 'installed app'
}

Test-That 'uninstall succeeds' ((Invoke-Uninstall $defaultDir 'uninstall.log') -eq 0)
Test-That 'uninstall removes the program folder' (-not (Test-Path $defaultDir))
Test-That 'uninstall removes the Start Menu shortcut' (-not (Test-Path $startShortcut))
Test-That 'uninstall removes the Windows Settings entry' (-not (Test-Path $uninstallKey))
Test-That 'uninstall keeps user settings' (Test-Path (Join-Path $dataDir 'desktop.json'))

# Upgrade from a lower version installed to a chosen folder with a Desktop shortcut
Test-That 'older version installs to a chosen folder' ((Invoke-Setup $baseline 'baseline.log' @("/DIR=`"$customDir`"", '/TASKS=desktopicon')) -eq 0)
Test-That 'chosen folder is used' (Test-Path (Join-Path $customDir 'Sonicast.exe'))
Test-That 'Desktop shortcut is created when selected' (Test-Path $desktopShortcut)

$settingsPath = Join-Path $dataDir 'desktop.json'
$settings = Get-Content $settingsPath -Raw | ConvertFrom-Json
$settings.MasterVolume = 37
$settings | ConvertTo-Json -Depth 8 | Set-Content $settingsPath
New-Item -ItemType Directory -Force (Join-Path $dataDir 'calibration') | Out-Null
Set-Content (Join-Path $dataDir 'calibration' 'keep.marker') 'calibration data'
$before = Get-DataHashes

Test-That 'upgrade succeeds' ((Invoke-Setup $setup 'upgrade.log') -eq 0)
Test-That 'upgrade stays in the chosen folder' ((Get-Registration 'InstallLocation').TrimEnd('\') -eq $customDir)
Test-That 'upgrade does not add a second copy' (-not (Test-Path $defaultDir))
Test-That 'upgrade updates the version' ((Get-Registration 'DisplayVersion') -eq $version)
Test-That 'upgrade keeps the Desktop shortcut' (Test-Path $desktopShortcut)
Test-That 'upgrade leaves settings and calibration unchanged' (-not (Compare-Object $before (Get-DataHashes)))
Test-That 'reinstall over the same version succeeds' ((Invoke-Setup $setup 'reinstall.log') -eq 0)
Test-That 'reinstall leaves settings and calibration unchanged' (-not (Compare-Object $before (Get-DataHashes)))

$app = Start-App $customDir
Test-That 'upgraded app opens its window' (-not $app.HasExited -and $app.MainWindowHandle -ne 0)
if (-not $app.HasExited) { Stop-App $app 'upgraded app' }
Test-That 'app keeps the saved setting' ((Get-Content $settingsPath -Raw | ConvertFrom-Json).MasterVolume -eq 37)

Test-That 'uninstall after upgrade succeeds' ((Invoke-Uninstall $customDir 'uninstall-upgraded.log') -eq 0)
Test-That 'chosen folder is removed' (-not (Test-Path $customDir))
Test-That 'both shortcuts are removed' (-not (Test-Path $desktopShortcut) -and -not (Test-Path $startShortcut))
Test-That 'calibration survives uninstall' (Test-Path (Join-Path $dataDir 'calibration' 'keep.marker'))

# Portable copy
$app = Start-App $portable
Test-That 'portable app opens its window' (-not $app.HasExited -and $app.MainWindowHandle -ne 0)
if (-not $app.HasExited) { Stop-App $app 'portable app' }

$crashes = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = '.NET Runtime', 'Application Error' } -ErrorAction SilentlyContinue |
    Where-Object { $_.Message -match 'Sonicast' })
$crashes | ForEach-Object { Write-Host $_.Message }
Test-That 'no crash was recorded' ($crashes.Count -eq 0)

if ($failures.Count -gt 0) { throw "$($failures.Count) installer check(s) failed: $($failures -join '; ')" }
Write-Host 'All installer checks passed.'
