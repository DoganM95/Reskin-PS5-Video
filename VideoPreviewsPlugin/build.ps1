# Builds ReskinVideoPreviews.dll with the C# compiler that ships with .NET Framework 4.x
# (no Visual Studio / .NET SDK needed) and optionally installs it into Playnite.
#
#   .\build.ps1 -PlaynitePath "C:\path\to\Playnite"            # build only
#   .\build.ps1 -PlaynitePath "C:\path\to\Playnite" -Install   # build + copy into Extensions
param(
    [Parameter(Mandatory = $true)][string]$PlaynitePath,
    [switch]$Install
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\WPF'
$out = Join-Path $here 'bin'
New-Item -ItemType Directory -Force $out | Out-Null

$refs = @(
    (Join-Path $PlaynitePath 'Playnite.SDK.dll'),
    (Join-Path $wpf 'PresentationFramework.dll'),
    (Join-Path $wpf 'PresentationCore.dll'),
    (Join-Path $wpf 'WindowsBase.dll'),
    'System.Xaml.dll', 'System.dll', 'System.Core.dll', 'System.Net.dll'
) | ForEach-Object { "/reference:`"$_`"" }

$sources = Get-ChildItem (Join-Path $here 'src') -Filter *.cs | ForEach-Object { "`"$($_.FullName)`"" }
& $csc /nologo /target:library /optimize+ /platform:anycpu /out:"$out\ReskinVideoPreviews.dll" @refs @sources
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
Copy-Item (Join-Path $here 'extension.yaml'), (Join-Path $here 'icon.png') $out -Force
Write-Host "Built $out\ReskinVideoPreviews.dll"

if ($Install) {
    $target = Join-Path $PlaynitePath 'Extensions\ReskinVideoPreviews_7c1e4a52-9d3b-4f6e-a8b1-5e2c0d9f7a31'
    New-Item -ItemType Directory -Force $target | Out-Null
    Copy-Item "$out\*" $target -Force
    Write-Host "Installed to $target"
}
