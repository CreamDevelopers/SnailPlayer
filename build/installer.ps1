# Publishes SnailPlayer (self-contained, x64) and builds out/installer/SnailPlayer-Setup-<version>-x64.exe.
#   ./build/installer.ps1 [-SkipPublish]
# Needs native/bin (./build/get-engine.ps1) and Inno Setup 7.1 (winget install JRSoftware.InnoSetup.7).
param([switch]$SkipPublish)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$publish = Join-Path $root 'out\publish\x64'
[xml]$props = [IO.File]::ReadAllText((Join-Path $root 'Directory.Build.props'))
$version = $props.Project.PropertyGroup.Version

if (-not $SkipPublish) {
    if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
    # ReadyToRun: compiled ahead, so starting does not wait for the JIT. Built in a folder of its own: the player may be running.
    dotnet publish (Join-Path $root 'src\SnailPlayer.App') -c Release -r win-x64 -p:Platform=x64 -p:PublishReadyToRun=true --artifacts-path (Join-Path $root 'out\build') -o $publish -nologo -v q
    if ($LASTEXITCODE) { throw 'dotnet publish failed' }
}
foreach ($f in 'SnailPlayer.exe', 'yks_engine.dll', 'ktc.wasm', 'Assets\Fonts\NotoSansJP.ttf') {
    if (-not (Test-Path (Join-Path $publish $f))) { throw "$f is missing from the published app" }
}

# The wizard's picture: the largest image in the icon.
Add-Type -AssemblyName System.Drawing
$logo = Join-Path $root 'out\logo.png'
$bytes = [IO.File]::ReadAllBytes((Join-Path $root 'src\SnailPlayer.App\Assets\Snail.ico'))
$best = 0..([BitConverter]::ToUInt16($bytes, 4) - 1) | ForEach-Object {
    $e = 6 + 16 * $_
    [pscustomobject]@{ Width = $(if ($bytes[$e]) { [int]$bytes[$e] } else { 256 }); Size = [BitConverter]::ToInt32($bytes, $e + 8); At = [BitConverter]::ToInt32($bytes, $e + 12) }
} | Sort-Object Width -Descending | Select-Object -First 1
[IO.File]::WriteAllBytes($logo, $bytes[$best.At..($best.At + $best.Size - 1)])

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe", "$env:ProgramFiles\Inno Setup 7\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 7 is required (winget install JRSoftware.InnoSetup.7).' }
& $iscc -q "-DAppVersion=$version" "-DSourceDir=$publish" "-DLogo=$logo" (Join-Path $root 'installer\SnailPlayer.iss')
if ($LASTEXITCODE) { throw 'ISCC failed' }
Get-Item (Join-Path $root "out\installer\SnailPlayer-Setup-$version-x64.exe")
