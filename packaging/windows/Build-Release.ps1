#Requires -Version 7
<#
.SYNOPSIS
    Builds the Windows release files: installer, portable ZIP and SHA-256 checksums.
.DESCRIPTION
    Publishes the desktop app self-contained for win-x64 with ReadyToRun, adds license files, and writes the
    release files to artifacts/dist. It does not run tests or install anything.
.PARAMETER InnoCompiler
    Path to ISCC.exe. Get-InnoSetup.ps1 provides one.
.PARAMETER SkipInstaller
    Build only the portable ZIP and checksums.
.PARAMETER UpgradeBaseline
    Also build a lower-versioned installer in artifacts/test, used only to test upgrades.
#>
param(
    [string]$InnoCompiler = $env:ISCC,
    [switch]$SkipInstaller,
    [switch]$UpgradeBaseline
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$artifacts = Join-Path $root 'artifacts'
$app = Join-Path $artifacts 'publish' 'Sonicast'
$dist = Join-Path $artifacts 'dist'

$version = ([string]((Select-Xml -Path (Join-Path $root 'Directory.Build.props') -XPath '//Version').Node.InnerText)).Trim()
if ($version -notmatch '^(\d+\.\d+\.\d+)(?:-[a-z]+\.(\d+))?$') {
    throw "Unsupported version '$version'. Use 1.2.3 or 1.2.3-beta.4."
}
$fileVersion = "$($Matches[1]).$(if ($Matches.ContainsKey(2)) { $Matches[2] } else { 0 })"

if (-not $SkipInstaller -and -not ($InnoCompiler -and (Test-Path $InnoCompiler))) {
    throw 'ISCC.exe was not found. Pass -InnoCompiler (see Get-InnoSetup.ps1) or use -SkipInstaller.'
}

foreach ($folder in (Join-Path $artifacts 'publish'), $dist, (Join-Path $artifacts 'test')) {
    if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
}
New-Item -ItemType Directory -Force $dist | Out-Null

# No debug symbols: the XAML compiler writes local source paths into them.
dotnet publish (Join-Path $root 'src/Sonicast.Desktop/Sonicast.Desktop.csproj') `
    -c Release -r win-x64 --self-contained true -o $app -warnaserror -nr:false `
    -p:ContinuousIntegrationBuild=true -p:DebugType=none -p:DebugSymbols=false -p:SatelliteResourceLanguages=en
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

# Native debug symbols and XML API documentation arrive with packages and are not needed at run time.
Get-ChildItem $app -Recurse -File -Include *.pdb, *.xml | Remove-Item -Force

Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') $app
Copy-Item (Join-Path $PSScriptRoot 'README.txt') $app

# Ship the license and notice files of every package that contributes to the output.
$dependencies = Get-Content (Join-Path $app 'Sonicast.deps.json') -Raw | ConvertFrom-Json
$packages = (dotnet nuget locals global-packages --list) -replace '^.*?:\s*', ''
foreach ($library in $dependencies.libraries.PSObject.Properties) {
    if ($library.Value.type -notin 'package', 'runtimepack') { continue }
    $name, $packageVersion = $library.Name.Split('/')
    $name = $name -replace '^runtimepack\.', ''
    $folder = Join-Path $packages $name.ToLowerInvariant() $packageVersion.ToLowerInvariant()
    if (-not (Test-Path $folder)) { throw "Package folder not found for $($library.Name)." }
    $files = @(Get-ChildItem $folder -File | Where-Object Name -Match 'license|notice')
    if ($files.Count -gt 0) {
        $target = New-Item -ItemType Directory -Force (Join-Path $app 'licenses' $name)
        $files | Copy-Item -Destination $target
    }
}

foreach ($required in 'Sonicast.exe', 'coreclr.dll', 'hostfxr.dll', 'LICENSE', 'THIRD-PARTY-NOTICES.md') {
    if (-not (Test-Path (Join-Path $app $required))) { throw "Published output is missing $required." }
}

$zip = Join-Path $dist "Sonicast-$version-win-x64-portable.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, [IO.Compression.CompressionLevel]::SmallestSize, $true)

function Invoke-Compiler([string[]]$Arguments) {
    & $InnoCompiler /Qp @Arguments (Join-Path $PSScriptRoot 'sonicast.iss')
    if ($LASTEXITCODE -ne 0) { throw 'The installer did not compile.' }
}

if (-not $SkipInstaller) {
    Invoke-Compiler @("/DAppVersion=$version", "/DFileVersion=$fileVersion", "/DSourceDir=$app", "/O$dist")
    if ($UpgradeBaseline) {
        Invoke-Compiler @('/DAppVersion=0.0.9', '/DFileVersion=0.0.9.0', "/DSourceDir=$app",
            "/O$(Join-Path $artifacts 'test')", '/DOutputName=Sonicast-Setup-upgrade-baseline')
    }
}

$sums = Get-ChildItem $dist -File | Sort-Object Name | ForEach-Object {
    "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)"
}
Set-Content (Join-Path $dist 'SHA256SUMS.txt') $sums

$installedSize = (Get-ChildItem $app -Recurse -File | Measure-Object Length -Sum).Sum
"Version $version"
"Application folder: {0:N1} MiB" -f ($installedSize / 1MB)
Get-ChildItem $dist -File | ForEach-Object { "{0}  {1:N1} MiB" -f $_.FullName, ($_.Length / 1MB) }
Get-Content (Join-Path $dist 'SHA256SUMS.txt')
