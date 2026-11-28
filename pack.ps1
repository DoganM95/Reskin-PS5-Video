# Builds the installable packages into .\dist:
#   - the fullscreen theme      (.pthm)  from .\source
#   - the Video Previews add-on (.pext)  from .\VideoPreviewsPlugin
# Double-clicking either file (with Playnite installed) installs it.
#
#   .\pack.ps1 -PlaynitePath "C:\path\to\Playnite"
#
# Needs a Playnite installation for Playnite.SDK.dll (to compile the add-on) and Toolbox.exe (to pack).
param(
    [Parameter(Mandatory = $true)][string]$PlaynitePath
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$toolbox = Join-Path $PlaynitePath 'Toolbox.exe'
if (-not (Test-Path $toolbox)) { throw "Toolbox.exe not found in $PlaynitePath" }

$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
Get-ChildItem $dist -Include *.pthm, *.pext -Recurse | Remove-Item -Force

# Add-on: compile, then pack the build output.
& (Join-Path $root 'VideoPreviewsPlugin\build.ps1') -PlaynitePath $PlaynitePath
& $toolbox pack (Join-Path $root 'VideoPreviewsPlugin\bin') $dist
if ($LASTEXITCODE -ne 0) { throw "Packing the add-on failed" }

# Theme.
& $toolbox pack (Join-Path $root 'source') $dist
if ($LASTEXITCODE -ne 0) { throw "Packing the theme failed" }

Get-ChildItem $dist | Format-Table Name, @{ n = 'Size (KB)'; e = { [int]($_.Length / 1KB) } } -AutoSize
