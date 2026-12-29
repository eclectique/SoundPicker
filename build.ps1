<#
.SYNOPSIS
  Builds bin\SoundPicker.exe with the C# compiler that ships with Windows (.NET Framework 4.x); no SDK needed.
  -Package also writes dist\SoundPicker-<version>-win.zip with the exe and the README.
#>
param([switch]$Package)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw 'The .NET Framework 4 C# compiler (csc.exe) was not found.' }

$icon = Join-Path $root 'app.ico'
if (-not (Test-Path $icon)) { & (Join-Path $root 'make-icon.ps1') -Path $icon }

$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null
$exe = Join-Path $bin 'SoundPicker.exe'
$sources = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName }

& $csc /nologo /target:winexe /optimize+ /platform:anycpu "/out:$exe" "/win32icon:$icon" "/resource:$icon,SoundPicker.app.ico" `
    /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll `
    /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll $sources
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
Write-Output "Built $exe"

if ($Package) {
    $version = (Get-Item $exe).VersionInfo.FileVersion -replace '\.0$', ''
    $dist = Join-Path $root 'dist'
    New-Item -ItemType Directory -Force $dist | Out-Null
    $zip = Join-Path $dist "SoundPicker-$version-win.zip"
    if (Test-Path $zip) { Remove-Item $zip }
    Compress-Archive -Path $exe, (Join-Path $root 'README.md') -DestinationPath $zip
    Write-Output "Packaged $zip"
}
