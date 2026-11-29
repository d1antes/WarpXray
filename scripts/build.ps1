param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root "src\WarpXray\WarpXray.csproj"
$out = Join-Path $root "out"

Write-Host "Сборка WarpXray ($Configuration, $Runtime)..." -ForegroundColor Cyan

dotnet publish $project -c $Configuration -r $Runtime --self-contained true -p:PublishSingleFile=false -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish завершился с кодом $LASTEXITCODE" }

# Ядра не лежат в git — копируем из корня, если они там есть.
$cores = Join-Path $root "cores"
if (Test-Path $cores) {
    $target = Join-Path $out "cores"
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    Copy-Item (Join-Path $cores "*") $target -Recurse -Force
    Write-Host "Ядра скопированы в $target" -ForegroundColor Green
}
else {
    Write-Warning "Папка cores не найдена: положите mihomo.exe, xray.exe, warpscout.exe, wintun.dll, geoip.dat, geosite.dat в .\cores"
}

Write-Host "Готово: $out" -ForegroundColor Green