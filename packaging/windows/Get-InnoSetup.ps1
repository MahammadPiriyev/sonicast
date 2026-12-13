#Requires -Version 7
<#
.SYNOPSIS
    Downloads the pinned Inno Setup compiler and unpacks it in portable mode.
.DESCRIPTION
    The download is checked against a pinned SHA-256 and its Authenticode signature. Portable mode writes only to
    the destination folder: no uninstall entry, shortcuts or file associations.
.OUTPUTS
    The full path of ISCC.exe.
#>
param(
    [Parameter(Mandatory)][string]$Destination
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$version = '6.7.4'
$sha256 = 'a549929319f9120716677c685535ca4671e4b937b5fdc87e2585f32d8eb30e8c'
$url = "https://github.com/jrsoftware/issrc/releases/download/is-$($version.Replace('.', '_'))/innosetup-$version.exe"

$Destination = [IO.Path]::GetFullPath($Destination)
$compiler = Join-Path $Destination 'ISCC.exe'
if (Test-Path $compiler) {
    return $compiler
}

New-Item -ItemType Directory -Force $Destination | Out-Null
$download = Join-Path ([IO.Path]::GetTempPath()) "innosetup-$version-$([guid]::NewGuid().ToString('N')).exe"
try {
    Invoke-WebRequest -Uri $url -OutFile $download
    $actual = (Get-FileHash $download -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $sha256) {
        throw "Inno Setup download does not match the pinned SHA-256 (got $actual)."
    }
    $signature = Get-AuthenticodeSignature $download
    if ($signature.Status -ne 'Valid') {
        throw "Inno Setup download has no valid signature ($($signature.Status))."
    }

    $setup = Start-Process $download -Wait -PassThru -ArgumentList @(
        '/PORTABLE=1', '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', "/DIR=`"$Destination`"")
    if ($setup.ExitCode -ne 0 -or -not (Test-Path $compiler)) {
        throw "Inno Setup could not be unpacked (exit code $($setup.ExitCode))."
    }
}
finally {
    Remove-Item $download -Force -ErrorAction SilentlyContinue
}

return $compiler
