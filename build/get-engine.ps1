# ビルド済みの再生エンジンを、インストール済みの YKSPlayer 2 (2.11.1) から native/ にコピーします。
param([string]$From = "$env:LOCALAPPDATA\Programs\YKSPlayer 2")
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not (Test-Path "$From\yks_engine.dll")) { throw "エンジンが見つかりません: $From" }
New-Item -ItemType Directory -Force "$root\native\bin", "$root\native\plugins" | Out-Null
foreach ($n in 'yks_engine.dll','wasmtime.dll','ktc.wasm','yks-plugin-host.exe','avutil-*.dll','swresample-*.dll','swscale-*.dll','avcodec-*.dll','avformat-*.dll') {
    Copy-Item "$From\$n" "$root\native\bin\" -Force
}
Copy-Item "$From\plugins\gme", "$From\plugins\xmp" "$root\native\plugins\" -Recurse -Force
Write-Host "コピーしました: $root\native"
