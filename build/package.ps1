<#
  Builds BelayConnect-<version>.msi from a staged folder on Windows, signing when a certificate is given.
  Everything Belay built is signed first, then the installer. Files from others keep their own signatures.

    .\package.ps1 -Stage artifacts\stage -Version 0.1.0 -Out artifacts [-Sign "<signtool arguments>"]
#>
param([Parameter(Mandatory)][string]$Stage, [Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$Out,
      [string]$Wix = "wix", [string[]]$Sign, [switch]$Unsigned)
$ErrorActionPreference = "Stop"
if (-not $Sign -and -not $Unsigned) { throw "Give -Sign, or -Unsigned for a build that must not leave a test computer." }
$Stage = (Resolve-Path $Stage).Path
$own = Get-ChildItem $Stage -Recurse -Include BelayConnect*.exe, BelayConnect*.dll
if ($Sign) { & signtool.exe sign /fd SHA256 /td SHA256 @Sign $own.FullName; if ($LASTEXITCODE) { throw "signing failed" } }
New-Item -ItemType Directory -Force $Out | Out-Null
$name = "BelayConnect-$Version$(if ($Unsigned) { '-UNSIGNED' }).msi"
$msi = Join-Path (Resolve-Path $Out).Path $name
& $Wix build (Join-Path $PSScriptRoot "..\installer\Package.wxs") -arch x64 -d "Stage=$Stage" -d "Version=$Version" -o $msi
if ($LASTEXITCODE) { throw "wix failed" }
if ($Sign) {
  & signtool.exe sign /fd SHA256 /td SHA256 /d "Belay Connect" @Sign $msi; if ($LASTEXITCODE) { throw "signing failed" }
  & signtool.exe verify /pa /all $msi; if ($LASTEXITCODE) { throw "the signature does not verify" }
}
"$((Get-FileHash $msi -Algorithm SHA256).Hash.ToLower())  $name"
